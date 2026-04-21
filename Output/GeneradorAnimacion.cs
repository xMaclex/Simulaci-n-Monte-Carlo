// ============================================================
//  GeneradorAnimacion.cs  —  Generador de GIF / PNG frames
//  Usa System.Drawing (Windows) con fallback a escritura PPM
//  Compatible .NET 6+
// ============================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SIREpidemia.Visualizacion
{
    using Secuencial;

    public static class GeneradorAnimacion
    {
        // Paleta de colores por estado (R, G, B)
        private static readonly (byte R, byte G, byte B)[] Paleta =
        {
            (52,  152, 219),  // S = azul cielo
            (231, 76,  60),   // I = rojo
            (46,  204, 113),  // R = verde
            (52,  73,  94),   // D = gris oscuro
        };

        // ── Exporta frames como imágenes PPM ─────────────────
        public static void ExportarFramesPPM(
            string carpetaSalida,
            List<Estado[,]> snapshots,
            int escala = 2)
        {
            Directory.CreateDirectory(carpetaSalida);

            for (int f = 0; f < snapshots.Count; f++)
            {
                var grid   = snapshots[f];
                int alto   = grid.GetLength(0) * escala;
                int ancho  = grid.GetLength(1) * escala;
                string ruta = Path.Combine(carpetaSalida, $"frame_{f:D4}.ppm");

                using var bw = new BinaryWriter(File.Open(ruta, FileMode.Create));
                // Cabecera PPM
                var header = Encoding.ASCII.GetBytes($"P6\n{ancho} {alto}\n255\n");
                bw.Write(header);

                for (int r = 0; r < grid.GetLength(0); r++)
                    for (int es = 0; es < escala; es++)    // escalar verticalmente
                        for (int c = 0; c < grid.GetLength(1); c++)
                            for (int esc = 0; esc < escala; esc++) // escalar horizontalmente
                            {
                                var (R, G, B) = Paleta[(int)grid[r, c]];
                                bw.Write(R); bw.Write(G); bw.Write(B);
                            }
            }

            Console.WriteLine($"  {snapshots.Count} frames PPM → {carpetaSalida}");
            EscribirScriptFFmpeg(carpetaSalida);
        }

        // ── Genera script de conversión con ffmpeg ────────────
        private static void EscribirScriptFFmpeg(string carpeta)
        {
            string scriptSh = Path.Combine(carpeta, "convertir.sh");
            File.WriteAllText(scriptSh,
                "#!/bin/bash\n" +
                "# Requiere ffmpeg instalado\n" +
                "ffmpeg -y -framerate 10 -i frame_%04d.ppm " +
                "-vf 'scale=iw:ih:flags=neighbor,format=yuv420p' " +
                "simulacion.mp4\n" +
                "# Para GIF:\n" +
                "ffmpeg -y -framerate 8 -i frame_%04d.ppm " +
                "-vf 'fps=8,scale=320:-1:flags=lanczos,split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse' " +
                "simulacion.gif\n");

            string scriptBat = Path.Combine(carpeta, "convertir.bat");
            File.WriteAllText(scriptBat,
                "@echo off\r\n" +
                "ffmpeg -y -framerate 10 -i frame_%%04d.ppm " +
                "-vf \"scale=iw:ih:flags=neighbor,format=yuv420p\" " +
                "simulacion.mp4\r\n");

            Console.WriteLine($"  Scripts de conversión: convertir.sh / convertir.bat");
        }

        // ── Exporta datos de serie temporal como CSV de calor ─
        public static void ExportarHeatmapCSV(
            string ruta,
            List<Estado[,]> snapshots,
            int paso = 10)
        {
            using var sw = new StreamWriter(ruta);
            sw.WriteLine("frame,fila,columna,estado");
            for (int f = 0; f < snapshots.Count; f += paso)
            {
                var g = snapshots[f];
                for (int r = 0; r < g.GetLength(0); r++)
                    for (int c = 0; c < g.GetLength(1); c++)
                        if (g[r, c] != Estado.S) // solo no-S para reducir tamaño
                            sw.WriteLine($"{f},{r},{c},{(int)g[r,c]}");
            }
        }
    }

    // =========================================================
    //  Generador de HTML interactivo para visualización
    //  (alternativa ligera sin dependencias externas)
    // =========================================================
    public static class GeneradorHTML
    {
        public static void ExportarDashboard(
            string ruta,
            int[] serieS, int[] serieI, int[] serieR, int[] serieD,
            List<(int Hilos, long Ms, double Speedup)> scaling,
            string titulo = "Simulación SIR")
        {
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang='es'><head>");
            sb.AppendLine("<meta charset='UTF-8'>");
            sb.AppendLine($"<title>{titulo}</title>");
            sb.AppendLine("<script src='https://cdn.jsdelivr.net/npm/chart.js'></script>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{font-family:monospace;background:#0a0a0f;color:#e0e0e0;margin:0;padding:24px}");
            sb.AppendLine("h1{color:#00d4ff;text-align:center;letter-spacing:4px}");
            sb.AppendLine(".grid{display:grid;grid-template-columns:1fr 1fr;gap:24px;max-width:1400px;margin:auto}");
            sb.AppendLine(".card{background:#111;border:1px solid #333;border-radius:8px;padding:20px}");
            sb.AppendLine("canvas{max-height:350px}");
            sb.AppendLine("</style></head><body>");
            sb.AppendLine($"<h1>⚕ {titulo.ToUpper()}</h1>");
            sb.AppendLine("<div class='grid'>");

            // Gráfica SIR
            sb.AppendLine("<div class='card'><h3>Curvas SIR</h3><canvas id='sirChart'></canvas></div>");
            // Gráfica Speedup
            sb.AppendLine("<div class='card'><h3>Strong Scaling (Speedup)</h3><canvas id='speedupChart'></canvas></div>");

            sb.AppendLine("</div><script>");

            // Datos SIR
            var dias = string.Join(",", new int[serieS.Length].Select2((_, i) => i));
            var dS   = string.Join(",", serieS);
            var dI   = string.Join(",", serieI);
            var dR   = string.Join(",", serieR);
            var dD   = string.Join(",", serieD);

            sb.AppendLine($@"
new Chart(document.getElementById('sirChart'),{{
  type:'line',
  data:{{
    labels:[{dias}],
    datasets:[
      {{label:'S (Susceptibles)',data:[{dS}],borderColor:'#3498db',fill:false,pointRadius:0}},
      {{label:'I (Infectados)',  data:[{dI}],borderColor:'#e74c3c',fill:false,pointRadius:0}},
      {{label:'R (Recuperados)',data:[{dR}],borderColor:'#2ecc71',fill:false,pointRadius:0}},
      {{label:'D (Muertos)',     data:[{dD}],borderColor:'#7f8c8d',fill:false,pointRadius:0}}
    ]
  }},
  options:{{responsive:true,plugins:{{legend:{{labels:{{color:'#eee'}}}}}},
    scales:{{x:{{ticks:{{color:'#aaa'}}}},y:{{ticks:{{color:'#aaa'}}}}}}}}
}});");

            // Datos Speedup
            if (scaling.Count > 0)
            {
                var labH = string.Join(",", scaling.Select(x => $"'{x.Hilos}t'"));
                var spUp = string.Join(",", scaling.Select(x => $"{x.Speedup:F3}"));
                var ideal = string.Join(",", scaling.Select(x => $"{x.Hilos}"));

                sb.AppendLine($@"
new Chart(document.getElementById('speedupChart'),{{
  type:'line',
  data:{{
    labels:[{labH}],
    datasets:[
      {{label:'Speedup Real',  data:[{spUp}], borderColor:'#f39c12',fill:false,tension:0.3}},
      {{label:'Speedup Ideal', data:[{ideal}],borderColor:'#bdc3c7',fill:false,borderDash:[5,5]}}
    ]
  }},
  options:{{responsive:true,plugins:{{legend:{{labels:{{color:'#eee'}}}}}},
    scales:{{x:{{ticks:{{color:'#aaa'}}}},y:{{ticks:{{color:'#aaa'}}}}}}}}
}});");
            }

            sb.AppendLine("</script></body></html>");
            File.WriteAllText(ruta, sb.ToString());
            Console.WriteLine($"  Dashboard HTML → {ruta}");
        }
    }

    // Extension helper
    internal static class Ext
    {
        public static IEnumerable<TResult> Select2<T, TResult>(
            this T[] arr, Func<T, int, TResult> f)
        {
            for (int i = 0; i < arr.Length; i++) yield return f(arr[i], i);
        }
    }
}
