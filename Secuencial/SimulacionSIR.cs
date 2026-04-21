
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace SIREpidemia.Secuencial
{
    // ─── Estados posibles de una célula ───────────────────────
    public enum Estado : byte { S = 0, I = 1, R = 2, D = 3 }

    // ─── Parámetros del modelo ────────────────────────────────
    public record ParametrosSIR(
        double Beta,   // Probabilidad de contagio por contacto
        double Gamma,  // Probabilidad de recuperación diaria
        double Mu,     // Probabilidad de muerte diaria (infectado)
        int Dias,      // Duración de la simulación
        int Alto,      // Filas de la grilla
        int Ancho      // Columnas de la grilla
    );

    // ─── Resultado de una simulación ─────────────────────────
    public record ResultadoSim(
        int[] SerieS,   // Susceptibles por día
        int[] SerieI,   // Infectados por día
        int[] SerieR,   // Recuperados por día
        int[] SerieD,   // Muertos por día
        double R0Estimado,
        long TiempoMs
    );

    // =========================================================
    //  Simulador secuencial principal
    // =========================================================
    public class SimuladorSecuencial
    {
        private readonly ParametrosSIR _p;
        private readonly Random _rng;

        // Vecinos de von Neumann (arriba, abajo, izq, der)
        private static readonly (int dr, int dc)[] Vecinos =
        {
            (-1,  0),
            ( 1,  0),
            ( 0, -1),
            ( 0,  1)
        };

        public SimuladorSecuencial(ParametrosSIR p, int semilla = 42)
        {
            _p   = p;
            _rng = new Random(semilla);
        }

        // ── Crea la grilla inicial con un infectado en el centro ──
        private Estado[,] InicializarGrilla(int infectadosIniciales = 1)
        {
            var g = new Estado[_p.Alto, _p.Ancho];
            // Todo S por defecto (byte 0 = S)
            // Colocar infectados iniciales en el centro
            int cr = _p.Alto  / 2;
            int cc = _p.Ancho / 2;
            for (int k = 0; k < infectadosIniciales; k++)
            {
                int r = Math.Clamp(cr + _rng.Next(-2, 3), 0, _p.Alto  - 1);
                int c = Math.Clamp(cc + _rng.Next(-2, 3), 0, _p.Ancho - 1);
                g[r, c] = Estado.I;
            }
            return g;
        }

        // ── Ejecuta una simulación completa ───────────────────
        public ResultadoSim Ejecutar(int infectadosIniciales = 5)
        {
            var sw = Stopwatch.StartNew();

            // Doble buffer: gridActual y gridSiguiente
            var gridActual    = InicializarGrilla(infectadosIniciales);
            var gridSiguiente = new Estado[_p.Alto, _p.Ancho];

            var serieS = new int[_p.Dias + 1];
            var serieI = new int[_p.Dias + 1];
            var serieR = new int[_p.Dias + 1];
            var serieD = new int[_p.Dias + 1];

            ContarEstados(gridActual, out serieS[0], out serieI[0], out serieR[0], out serieD[0]);

            int totalInfectadosAcum = serieI[0];

            for (int dia = 0; dia < _p.Dias; dia++)
            {
                // ── Paso de transición ──────────────────────────
                for (int r = 0; r < _p.Alto; r++)
                {
                    for (int c = 0; c < _p.Ancho; c++)
                    {
                        gridSiguiente[r, c] = Transicion(gridActual, r, c);
                    }
                }

                // ── Swap de buffers ─────────────────────────────
                (gridActual, gridSiguiente) = (gridSiguiente, gridActual);

                ContarEstados(gridActual,
                    out serieS[dia + 1],
                    out serieI[dia + 1],
                    out serieR[dia + 1],
                    out serieD[dia + 1]);

                totalInfectadosAcum += serieI[dia + 1];
            }

            sw.Stop();

            // R0 estimado = β / γ  (promedio de campo)
            double r0 = _p.Gamma > 0 ? _p.Beta / _p.Gamma : double.NaN;

            return new ResultadoSim(serieS, serieI, serieR, serieD, r0, sw.ElapsedMilliseconds);
        }

        // ── Reglas de transición para una celda ──────────────
        private Estado Transicion(Estado[,] g, int r, int c)
        {
            switch (g[r, c])
            {
                case Estado.S:
                    // ¿Algún vecino infectado contagia?
                    foreach (var (dr, dc) in Vecinos)
                    {
                        int nr = r + dr, nc = c + dc;
                        if (nr < 0 || nr >= _p.Alto || nc < 0 || nc >= _p.Ancho) continue;
                        if (g[nr, nc] == Estado.I && _rng.NextDouble() < _p.Beta)
                            return Estado.I;
                    }
                    return Estado.S;

                case Estado.I:
                    // ¿Muere?
                    if (_rng.NextDouble() < _p.Mu)  return Estado.D;
                    // ¿Se recupera?
                    if (_rng.NextDouble() < _p.Gamma) return Estado.R;
                    return Estado.I;

                case Estado.R:
                case Estado.D:
                    return g[r, c]; // estados absorbentes
                default:
                    return g[r, c];
            }
        }

        // ── Cuenta individuos en cada estado ─────────────────
        private static void ContarEstados(Estado[,] g, out int s, out int i, out int rr, out int d)
        {
            s = i = rr = d = 0;
            int alto = g.GetLength(0), ancho = g.GetLength(1);
            for (int r = 0; r < alto; r++)
                for (int c = 0; c < ancho; c++)
                    switch (g[r, c])
                    {
                        case Estado.S: s++;  break;
                        case Estado.I: i++;  break;
                        case Estado.R: rr++; break;
                        case Estado.D: d++;  break;
                    }
        }

        // ── Monte Carlo: N simulaciones ───────────────────────
        public static List<ResultadoSim> MonteCarlo(ParametrosSIR p, int n, bool verbose = true)
        {
            var resultados = new List<ResultadoSim>(n);
            for (int k = 0; k < n; k++)
            {
                var sim = new SimuladorSecuencial(p, semilla: k * 1337 + 7);
                var res = sim.Ejecutar();
                resultados.Add(res);
                if (verbose) Console.WriteLine($"  [Secuencial] Sim {k+1}/{n} — pico I={MaxPico(res.SerieI),7} — {res.TiempoMs}ms");
            }
            return resultados;
        }

        private static int MaxPico(int[] serie)
        {
            int m = 0;
            foreach (var v in serie) if (v > m) m = v;
            return m;
        }
    }

    // =========================================================
    //  Exportación CSV
    // =========================================================
    public static class ExportadorCSV
    {
        public static void ExportarSerie(string ruta, ResultadoSim res)
        {
            using var sw = new StreamWriter(ruta);
            sw.WriteLine("dia,S,I,R,D");
            for (int d = 0; d <= res.SerieS.Length - 1; d++)
                sw.WriteLine($"{d},{res.SerieS[d]},{res.SerieI[d]},{res.SerieR[d]},{res.SerieD[d]}");
        }

        public static void ExportarScaling(string ruta, List<(int Hilos, long Ms, double Speedup)> datos)
        {
            using var sw = new StreamWriter(ruta);
            sw.WriteLine("hilos,tiempo_ms,speedup,eficiencia");
            foreach (var (h, ms, sp) in datos)
                sw.WriteLine($"{h},{ms},{sp:F4},{(sp / h):F4}");
        }
    }
}
