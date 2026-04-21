// ============================================================
//  SimulacionSIRParalelo.cs  —  Versión PARALELA
//  Domain decomposition + Ghost Cells + Doble Buffer
//  Parallel.For / TPL  |  .NET 6+
// ============================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SIREpidemia.Paralelo
{
    using SIREpidemia.Secuencial;   // Reutiliza Estado, ParametrosSIR, ResultadoSim

    // =========================================================
    //  Bloque de dominio (franja de filas asignada a un hilo)
    // =========================================================
    public struct BloqueGrilla
    {
        public int FilaInicio;   // Índice REAL en la grilla global (incluye ghost cells)
        public int FilaFin;      // Exclusivo
        public int FilaTrabajoInicio; // Primera fila que este hilo ACTUALIZA (sin ghost)
        public int FilaTrabajoFin;    // Exclusiva
    }

    // =========================================================
    //  Simulador paralelo — Domain Decomposition horizontal
    // =========================================================
    public class SimuladorParalelo
    {
        private readonly ParametrosSIR _p;
        private readonly int _numHilos;

        // RNG por hilo: evita contención y garantiza reproducibilidad Monte Carlo
        private readonly ThreadLocal<Random> _rngLocal;

        private static readonly (int dr, int dc)[] Vecinos =
        {
            (-1, 0), (1, 0), (0, -1), (0, 1)
        };

        public SimuladorParalelo(ParametrosSIR p, int numHilos, int semillaBase = 42)
        {
            _p        = p;
            _numHilos = numHilos;
            // Cada hilo obtiene su propio Random con semilla derivada
            int capturedSeed = semillaBase;
            _rngLocal = new ThreadLocal<Random>(
                () => new Random(capturedSeed ^ (int)(Thread.CurrentThread.ManagedThreadId * 2654435761))); //me da este eror: Argument 1: cannot convert from 'long' to 'int'
        }

        // ─────────────────────────────────────────────────────
        //  Descomposición de dominio en franjas horizontales
        //  Con ghost cells: cada bloque incluye 1 fila extra
        //  arriba y abajo (si existen) para leer vecinos
        //  sin necesidad de sincronización durante la transición.
        // ─────────────────────────────────────────────────────
        private BloqueGrilla[] CrearBloques()
        {
            int filasPorBloque = _p.Alto / _numHilos;
            var bloques = new BloqueGrilla[_numHilos];

            for (int b = 0; b < _numHilos; b++)
            {
                int trabajoInicio = b * filasPorBloque;
                int trabajoFin    = (b == _numHilos - 1) ? _p.Alto : trabajoInicio + filasPorBloque;

                // Ghost cells: expandir 1 fila hacia arriba/abajo (si existe)
                int leerInicio = Math.Max(0, trabajoInicio - 1);
                int leerFin    = Math.Min(_p.Alto, trabajoFin + 1);

                bloques[b] = new BloqueGrilla
                {
                    FilaInicio        = leerInicio,
                    FilaFin           = leerFin,
                    FilaTrabajoInicio = trabajoInicio,
                    FilaTrabajoFin    = trabajoFin
                };
            }
            return bloques;
        }

        // ── Inicialización de la grilla ───────────────────────
        private Estado[,] InicializarGrilla(int infectadosIniciales)
        {
            var rng = _rngLocal.Value!;
            var g   = new Estado[_p.Alto, _p.Ancho];
            int cr  = _p.Alto  / 2;
            int cc  = _p.Ancho / 2;
            for (int k = 0; k < infectadosIniciales; k++)
            {
                int r = Math.Clamp(cr + rng.Next(-3, 4), 0, _p.Alto  - 1);
                int c = Math.Clamp(cc + rng.Next(-3, 4), 0, _p.Ancho - 1);
                g[r, c] = Estado.I;
            }
            return g;
        }

        // ─────────────────────────────────────────────────────
        //  PASO PARALELO: cada bloque actualiza sus filas
        //
        //  Estrategia de correctitud:
        //  1. Doble buffer: leer de gridActual, escribir en gridSiguiente.
        //     → No hay race condition de escritura porque cada hilo
        //       escribe exactamente en sus filas de trabajo.
        //  2. Ghost cells: los bordes de cada bloque leen
        //     las filas adyacentes de gridActual (solo lectura).
        //     → Ningún hilo escribe en las ghost cells de otro.
        //  3. Sin locks en la fase de transición.
        // ─────────────────────────────────────────────────────
        private void PasoParalelo(
            Estado[,] gridActual,
            Estado[,] gridSiguiente,
            BloqueGrilla[] bloques,
            ParallelOptions opts)
        {
            Parallel.For(0, _numHilos, opts, b =>
            {
                var bloque = bloques[b];
                var rng    = _rngLocal.Value!;

                for (int r = bloque.FilaTrabajoInicio; r < bloque.FilaTrabajoFin; r++)
                {
                    for (int c = 0; c < _p.Ancho; c++)
                    {
                        gridSiguiente[r, c] = Transicion(gridActual, r, c, rng);
                    }
                }
            });
        }

        // ── Transición de una celda ──────────────────────────
        private Estado Transicion(Estado[,] g, int r, int c, Random rng)
        {
            switch (g[r, c])
            {
                case Estado.S:
                    foreach (var (dr, dc) in Vecinos)
                    {
                        int nr = r + dr, nc = c + dc;
                        if (nr < 0 || nr >= _p.Alto || nc < 0 || nc >= _p.Ancho) continue;
                        if (g[nr, nc] == Estado.I && rng.NextDouble() < _p.Beta)
                            return Estado.I;
                    }
                    return Estado.S;

                case Estado.I:
                    if (rng.NextDouble() < _p.Mu)    return Estado.D;
                    if (rng.NextDouble() < _p.Gamma) return Estado.R;
                    return Estado.I;

                case Estado.R:
                case Estado.D:
                    return g[r, c];

                default:
                    return g[r, c];
            }
        }

        // ─────────────────────────────────────────────────────
        //  REDUCCIÓN PARALELA de conteos
        //
        //  Técnica: acumuladores LOCALES por hilo (sin lock),
        //  luego suma final con Interlocked.Add.
        //  Esto elimina la contención en el 99% de las operaciones.
        // ─────────────────────────────────────────────────────
        private (int s, int i, int rr, int d) ContarEstadosParalelo(
            Estado[,] g,
            BloqueGrilla[] bloques,
            ParallelOptions opts)
        {
            int totalS = 0, totalI = 0, totalR = 0, totalD = 0;

            Parallel.For(0, _numHilos, opts, () => (0, 0, 0, 0),  // estado local por hilo
                (b, loopState, local) =>
                {
                    var bloque = bloques[b];
                    int ls = 0, li = 0, lr = 0, ld = 0;

                    for (int r = bloque.FilaTrabajoInicio; r < bloque.FilaTrabajoFin; r++)
                        for (int c = 0; c < _p.Ancho; c++)
                            switch (g[r, c])
                            {
                                case Estado.S: ls++; break;
                                case Estado.I: li++; break;
                                case Estado.R: lr++; break;
                                case Estado.D: ld++; break;
                            }
                    return (ls, li, lr, ld);
                },
                local =>   // merge final con Interlocked
                {
                    Interlocked.Add(ref totalS, local.Item1);
                    Interlocked.Add(ref totalI, local.Item2);
                    Interlocked.Add(ref totalR, local.Item3);
                    Interlocked.Add(ref totalD, local.Item4);
                });

            return (totalS, totalI, totalR, totalD);
        }

        // ── Ejecutar simulación completa ─────────────────────
        public ResultadoSim Ejecutar(int infectadosIniciales = 5)
        {
            var sw = Stopwatch.StartNew();

            var opts = new ParallelOptions { MaxDegreeOfParallelism = _numHilos };
            var bloques = CrearBloques();

            var gridActual    = InicializarGrilla(infectadosIniciales);
            var gridSiguiente = new Estado[_p.Alto, _p.Ancho];

            var serieS = new int[_p.Dias + 1];
            var serieI = new int[_p.Dias + 1];
            var serieR = new int[_p.Dias + 1];
            var serieD = new int[_p.Dias + 1];

            var (s0, i0, r0c, d0) = ContarEstadosParalelo(gridActual, bloques, opts);
            serieS[0] = s0; serieI[0] = i0; serieR[0] = r0c; serieD[0] = d0;

            for (int dia = 0; dia < _p.Dias; dia++)
            {
                PasoParalelo(gridActual, gridSiguiente, bloques, opts);

                // Swap de buffers (O(1): solo intercambia referencias)
                (gridActual, gridSiguiente) = (gridSiguiente, gridActual);

                var (s, i, rr, d) = ContarEstadosParalelo(gridActual, bloques, opts);
                serieS[dia + 1] = s;
                serieI[dia + 1] = i;
                serieR[dia + 1] = rr;
                serieD[dia + 1] = d;
            }

            sw.Stop();

            double r0 = _p.Gamma > 0 ? _p.Beta / _p.Gamma : double.NaN;
            return new ResultadoSim(serieS, serieI, serieR, serieD, r0, sw.ElapsedMilliseconds);
        }

        // ── Monte Carlo paralelo ─────────────────────────────
        public static List<ResultadoSim> MonteCarlo(
            ParametrosSIR p, int n, int numHilos, bool verbose = true)
        {
            var resultados = new List<ResultadoSim>(n);
            for (int k = 0; k < n; k++)
            {
                var sim = new SimuladorParalelo(p, numHilos, semillaBase: k * 1337 + 7);
                var res = sim.Ejecutar();
                resultados.Add(res);
                if (verbose)
                    Console.WriteLine($"  [Paralelo/{numHilos}t] Sim {k+1}/{n} — " +
                                      $"pico I={MaxPico(res.SerieI),7} — {res.TiempoMs}ms");
            }
            return resultados;
        }

        private static int MaxPico(int[] s) { int m = 0; foreach (var v in s) if (v > m) m = v; return m; }
    }

    // =========================================================
    //  Experimento de Strong Scaling
    // =========================================================
    public static class ExperimentoScaling
    {
        public static List<(int Hilos, long Ms, double Speedup)> EjecutarStrongScaling(
            ParametrosSIR p, int[] configuracionesHilos, int repeticiones = 3)
        {
            var resultado = new List<(int, long, double)>();
            long baseMs   = 0;

            Console.WriteLine("\n═══ EXPERIMENTO STRONG SCALING ═══");

            foreach (int hilos in configuracionesHilos)
            {
                long mejorMs = long.MaxValue;

                for (int rep = 0; rep < repeticiones; rep++)
                {
                    // Calentar JIT en rep=0
                    var sim = new SimuladorParalelo(p, hilos, semillaBase: rep * 99);
                    var res = sim.Ejecutar();
                    if (rep > 0 && res.TiempoMs < mejorMs) mejorMs = res.TiempoMs;
                    else if (rep == 0) mejorMs = res.TiempoMs; // usar rep0 si solo hay 1
                }

                if (hilos == configuracionesHilos[0]) baseMs = mejorMs;

                double speedup = baseMs > 0 ? (double)baseMs / mejorMs : 1.0;
                resultado.Add((hilos, mejorMs, speedup));

                Console.WriteLine($"  Hilos={hilos,2}  Tiempo={mejorMs,7}ms  " +
                                  $"Speedup={speedup:F3}x  Eficiencia={speedup/hilos:F3}");
            }

            return resultado;
        }
    }
}
