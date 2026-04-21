// ============================================================
//  Program.cs  —  Punto de entrada principal
//  Orquesta: validación, Monte Carlo, scaling, exportación
//  .NET 6+  |  top-level statements
// ============================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SIREpidemia.Secuencial;
using SIREpidemia.Paralelo;


Console.OutputEncoding = System.Text.Encoding.UTF8;
PrintBanner();

// ═══════════════════════════════════════════════════════════
//  CONFIGURACIÓN
// ═══════════════════════════════════════════════════════════
int  GRID_VALIDACION    = 50;    // Grilla pequeña para validar
int  GRID_GRANDE        = 200;   // Usamos 200 para demo (1000 requiere RAM alta)
int  DIAS               = 365;
int  MC_SIMULACIONES    = 3;
int[] HILOS_SCALING     = { 1, 2, 4, 8 };
int  MAX_HILOS_SISTEMA  = Environment.ProcessorCount;

double BETA  = 0.30;   // Prob. contagio
double GAMMA = 0.05;   // Prob. recuperación
double MU    = 0.005;  // Prob. muerte

string OUT_DIR = "output";
Directory.CreateDirectory(OUT_DIR);

// ═══════════════════════════════════════════════════════════
//  PASO 1 ─ VALIDACIÓN con grilla 50×50
// ═══════════════════════════════════════════════════════════
Console.WriteLine("\n" + Sep("═") + " PASO 1: VALIDACIÓN (50×50) " + Sep("═"));

var pVal = new ParametrosSIR(BETA, GAMMA, MU, DIAS, GRID_VALIDACION, GRID_VALIDACION);

var simSeqVal = new SimuladorSecuencial(pVal, semilla: 1234);
var resSeq50  = simSeqVal.Ejecutar(infectadosIniciales: 3);

var simParVal = new SimuladorParalelo(pVal, numHilos: 2, semillaBase: 1234);
var resPar50  = simParVal.Ejecutar(infectadosIniciales: 3);

Console.WriteLine($"\n  [Secuencial 50×50]  Día final → S={resSeq50.SerieS[^1]:N0}  " +
                  $"I={resSeq50.SerieI[^1]:N0}  R={resSeq50.SerieR[^1]:N0}  D={resSeq50.SerieD[^1]:N0}");
Console.WriteLine($"  [Paralelo   50×50]  Día final → S={resPar50.SerieS[^1]:N0}  " +
                  $"I={resPar50.SerieI[^1]:N0}  R={resPar50.SerieR[^1]:N0}  D={resPar50.SerieD[^1]:N0}");

// Verificación de conservación: S+I+R+D == Total en todo momento
ValidarConservacion(resSeq50, GRID_VALIDACION * GRID_VALIDACION, "Secuencial");
ValidarConservacion(resPar50, GRID_VALIDACION * GRID_VALIDACION, "Paralelo");

ExportadorCSV.ExportarSerie(Path.Combine(OUT_DIR, "serie_secuencial_50.csv"), resSeq50);
ExportadorCSV.ExportarSerie(Path.Combine(OUT_DIR, "serie_paralelo_50.csv"),   resPar50);

// ═══════════════════════════════════════════════════════════
//  PASO 2 ─ MONTE CARLO (grilla grande)
// ═══════════════════════════════════════════════════════════
Console.WriteLine("\n" + Sep("═") + $" PASO 2: MONTE CARLO ({GRID_GRANDE}×{GRID_GRANDE}) " + Sep("═"));

var pGrande = new ParametrosSIR(BETA, GAMMA, MU, DIAS, GRID_GRANDE, GRID_GRANDE);

Console.WriteLine("\n  ── Versión Secuencial ──");
var mcSeq = SimuladorSecuencial.MonteCarlo(pGrande, MC_SIMULACIONES, verbose: true);

Console.WriteLine("\n  ── Versión Paralela ──");
var mcPar = SimuladorParalelo.MonteCarlo(pGrande, MC_SIMULACIONES,
             numHilos: Math.Min(4, MAX_HILOS_SISTEMA), verbose: true);

// Exportar primera simulación Monte Carlo
ExportadorCSV.ExportarSerie(Path.Combine(OUT_DIR, $"mc_secuencial_sim0_{GRID_GRANDE}.csv"), mcSeq[0]);
ExportadorCSV.ExportarSerie(Path.Combine(OUT_DIR, $"mc_paralelo_sim0_{GRID_GRANDE}.csv"),   mcPar[0]);

// Estadísticas Monte Carlo
ImprimirEstadisticasMC("Secuencial", mcSeq);
ImprimirEstadisticasMC("Paralelo",   mcPar);

// ═══════════════════════════════════════════════════════════
//  PASO 3 ─ STRONG SCALING
// ═══════════════════════════════════════════════════════════
Console.WriteLine("\n" + Sep("═") + $" PASO 3: STRONG SCALING ({GRID_GRANDE}×{GRID_GRANDE}) " + Sep("═"));

// Limitar a hilos disponibles en el sistema
var hilosDisponibles = HILOS_SCALING.Where(h => h <= MAX_HILOS_SISTEMA).ToArray();
if (!hilosDisponibles.Contains(MAX_HILOS_SISTEMA) && MAX_HILOS_SISTEMA > 1)
    hilosDisponibles = hilosDisponibles.Append(MAX_HILOS_SISTEMA).OrderBy(x => x).ToArray();

Console.WriteLine($"  Sistema: {MAX_HILOS_SISTEMA} núcleos lógicos");
Console.WriteLine($"  Configuraciones a probar: {string.Join(", ", hilosDisponibles)} hilos");

var scalingData = ExperimentoScaling.EjecutarStrongScaling(pGrande, hilosDisponibles, repeticiones: 2);

string csvScaling = Path.Combine(OUT_DIR, "strong_scaling.csv");
ExportadorCSV.ExportarScaling(csvScaling, scalingData);
Console.WriteLine($"\n  Resultados exportados → {csvScaling}");

// ═══════════════════════════════════════════════════════════
//  PASO 4 ─ COMPARACIÓN SECUENCIAL vs PARALELO
// ═══════════════════════════════════════════════════════════
Console.WriteLine("\n" + Sep("═") + " PASO 4: COMPARACIÓN SEQ vs PAR " + Sep("═"));

var swSeq = Stopwatch.StartNew();
var simSeqComp = new SimuladorSecuencial(pGrande, semilla: 999);
var resSeqComp = simSeqComp.Ejecutar();
swSeq.Stop();

var swPar = Stopwatch.StartNew();
var simParComp = new SimuladorParalelo(pGrande, numHilos: Math.Min(4, MAX_HILOS_SISTEMA), semillaBase: 999);
var resParComp = simParComp.Ejecutar();
swPar.Stop();

double spComp = (double)swSeq.ElapsedMilliseconds / Math.Max(1, swPar.ElapsedMilliseconds);
Console.WriteLine($"\n  Secuencial : {swSeq.ElapsedMilliseconds,7} ms");
Console.WriteLine($"  Paralelo   : {swPar.ElapsedMilliseconds,7} ms");
Console.WriteLine($"  Speedup    : {spComp:F3}×");
Console.WriteLine($"  R0 estimado: {resSeqComp.R0Estimado:F3}");

// ═══════════════════════════════════════════════════════════
//  PASO 5 ─ EXPORTAR FRAMES PPM (grilla pequeña para animación)
// ═══════════════════════════════════════════════════════════
Console.WriteLine("\n" + Sep("═") + " PASO 5: GENERANDO FRAMES ANIMACIÓN " + Sep("═"));

var pAnim = new ParametrosSIR(BETA, GAMMA, MU, 120, 80, 80);
var framesSeq = CapturarFrames(pAnim, 1, 80, "secuencial");
var framesPar = CapturarFrames(pAnim, 4, 80, "paralelo");

Helpers.ExportarFramesPPM(framesSeq, Path.Combine(OUT_DIR, "frames_secuencial"), escala: 4); //linea me da error 'Helpers.ExportarFramesPPM(List<Estado[*,*]>, string, int)' is inaccessible due to its protection level
Helpers.ExportarFramesPPM(framesPar, Path.Combine(OUT_DIR, "frames_paralelo"),   escala: 4); //linea me da error 'Helpers.ExportarFramesPPM(List<Estado[*,*]>, string, int)' is inaccessible due to its protection level

// ═══════════════════════════════════════════════════════════
//  PASO 6 ─ TABLA RESUMEN FINAL
// ═══════════════════════════════════════════════════════════
Console.WriteLine("\n" + Sep("═") + " RESUMEN FINAL " + Sep("═"));
Console.WriteLine();
Console.WriteLine("  ┌─────────────────────────────────────────────────────┐");
Console.WriteLine("  │         TABLA DE STRONG SCALING                     │");
Console.WriteLine("  ├──────────┬──────────────┬───────────┬───────────────┤");
Console.WriteLine("  │  Hilos   │  Tiempo (ms) │  Speedup  │  Eficiencia   │");
Console.WriteLine("  ├──────────┼──────────────┼───────────┼───────────────┤");
foreach (var (h, ms, sp) in scalingData)
    Console.WriteLine($"  │ {h,8} │ {ms,12:N0} │ {sp,9:F3} │ {sp/h,13:F3} │");
Console.WriteLine("  └──────────┴──────────────┴───────────┴───────────────┘");

Console.WriteLine($"\n  Archivos generados en: ./{OUT_DIR}/");
Console.WriteLine("  ■ serie_secuencial_50.csv");
Console.WriteLine("  ■ serie_paralelo_50.csv");
Console.WriteLine("  ■ strong_scaling.csv");
Console.WriteLine("  ■ frames_secuencial/ (convertir con convertir.sh)");
Console.WriteLine("  ■ frames_paralelo/   (convertir con convertir.sh)");
Console.WriteLine("\n  Para generar GIF/MP4: cd output/frames_secuencial && bash convertir.sh\n");

// ═══════════════════════════════════════════════════════════
//  HELPERS LOCALES
// ═══════════════════════════════════════════════════════════

static void ValidarConservacion(ResultadoSim res, int total, string nombre)
{
    bool ok = true;
    for (int d = 0; d <= res.SerieS.Length - 1; d++)
    {
        int suma = res.SerieS[d] + res.SerieI[d] + res.SerieR[d] + res.SerieD[d];
        if (suma != total) { ok = false; break; }
    }
    Console.WriteLine($"  Conservación ({nombre}): {(ok ? "✓ OK" : "✗ ERROR")} — total={total:N0}");
}

static void ImprimirEstadisticasMC(string nombre, List<ResultadoSim> sims)
{
    var picos = sims.Select(s => s.SerieI.Max()).ToArray();
    double media = picos.Average();
    double std   = Math.Sqrt(picos.Select(v => Math.Pow(v - media, 2)).Average());
    Console.WriteLine($"\n  [{nombre}] Pico I: media={media:N0} ± {std:N0}  " +
                      $"(min={picos.Min():N0}, max={picos.Max():N0})");
}

static string Sep(string c) => new string(c[0], 20);

static void PrintBanner()
{
    Console.ForegroundColor = ConsoleColor.Cyan;
    Console.WriteLine(@"
  ╔══════════════════════════════════════════════════════════╗
  ║   SIMULACIÓN EPIDÉMICA SIR — MONTE CARLO PARALELO        ║
  ║   Grilla 2D · Domain Decomposition · Ghost Cells         ║
  ║   .NET 6+ · Parallel.For · ThreadLocal<Random>           ║
  ╚══════════════════════════════════════════════════════════╝");
    Console.ResetColor();
}

// ── Funciones locales para CapturarFrames ──────────
static Estado[,] InicializarGrillaLocal(ParametrosSIR p, Random rng)
{
    var g = new Estado[p.Alto, p.Ancho];
    g[p.Alto / 2, p.Ancho / 2] = Estado.I;
    return g;
}

static (int tI, int tF)[] CrearBloquesLocal(ParametrosSIR p, int hilos)
{
    int fp  = p.Alto / hilos;
    var bl  = new (int, int)[hilos];
    for (int b = 0; b < hilos; b++)
        bl[b] = (b * fp, b == hilos - 1 ? p.Alto : (b + 1) * fp);
    return bl;
}

// ── Captura snapshots de una simulación paralela ──────────
static List<Estado[,]> CapturarFrames(
    ParametrosSIR p, int hilos, int frecuencia, string tipo)
{
    var rng     = new Random(12345);
    var gridAct = InicializarGrillaLocal(p, rng);//tengo este error: 'Helpers' does not contain a definition for 'InicializarGrillaLocal'
    var gridSig = new Estado[p.Alto, p.Ancho];
    var frames  = new List<Estado[,]>();

    var opts   = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = hilos };
    var bloques = CrearBloquesLocal(p, hilos);//tengo este error: 'Helpers' does not contain a definition for 'CrearBloquesLocal'

    frames.Add(Helpers.Clonar(gridAct)); // tengo este error: 'Helpers.Clonar(Estado[*,*])' is inaccessible due to its protection level

    for (int dia = 0; dia < p.Dias; dia++)
    {
        Helpers.PasoLocal(gridAct, gridSig, p, bloques, opts, rng); // tengo este error: 'Helpers.PasoLocal(Estado[*,*], Estado[*,*], ParametrosSIR, (int, int)[], ParallelOptions, Random)' is inaccessible due to its protection level
        (gridAct, gridSig) = (gridSig, gridAct);
        if (dia % frecuencia == 0 || dia == p.Dias - 1)
            frames.Add(Helpers.Clonar(gridAct)); //tengo este error: 'Helpers.Clonar(Estado[*,*])' is inaccessible due to its protection level
    }

    Console.WriteLine($"  [{tipo}] {frames.Count} frames capturados");
    return frames;
}

public static class Helpers
{
    public static (int dr, int dc)[] VecinosLocal = { (-1,0),(1,0),(0,-1),(0,1) };

    public static void PasoLocal(
        Estado[,] act, Estado[,] sig,
        ParametrosSIR p, (int, int)[] bloques,
        System.Threading.Tasks.ParallelOptions opts, Random rng)
    {
        Parallel.For(0, bloques.Length, opts, b => //tengo este error: The name 'Parallel' does not exist in the current context
        {
            var (ri, rf) = bloques[b];
            var rngL = new Random(rng.Next());
            for (int r = ri; r < rf; r++)
                for (int c = 0; c < p.Ancho; c++)
                    sig[r, c] = TransicionLocal(act, r, c, p, rngL);
        });
    }

    public static Estado TransicionLocal(Estado[,] g, int r, int c, ParametrosSIR p, Random rng)
{
    switch (g[r, c])
    {
        case Estado.S:
            foreach (var (dr, dc) in VecinosLocal)
            {
                int nr = r+dr, nc = c+dc;
                if (nr < 0 || nr >= p.Alto || nc < 0 || nc >= p.Ancho) continue;
                if (g[nr, nc] == Estado.I && rng.NextDouble() < p.Beta) return Estado.I;
            }
            return Estado.S;
        case Estado.I:
            if (rng.NextDouble() < p.Mu)    return Estado.D;
            if (rng.NextDouble() < p.Gamma) return Estado.R;
            return Estado.I;
        default: return g[r, c];
    }
}

    public static Estado[,] Clonar(Estado[,] g)
{
    int a = g.GetLength(0), w = g.GetLength(1);
    var c = new Estado[a, w];
    Array.Copy(g, c, g.Length);
    return c;
}

    public static void ExportarFramesPPM(List<Estado[,]> frames, string dir, int escala)
{
    Directory.CreateDirectory(dir);
    (byte R, byte G, byte B)[] pal =
    {
        (52, 152, 219), (231, 76, 60), (46, 204, 113), (52, 73, 94)
    };
    for (int f = 0; f < frames.Count; f++)
    {
        var grid  = frames[f];
        int alto  = grid.GetLength(0) * escala;
        int ancho = grid.GetLength(1) * escala;
        using var bw = new System.IO.BinaryWriter(
            System.IO.File.Open(Path.Combine(dir, $"frame_{f:D4}.ppm"), System.IO.FileMode.Create));
        var hdr = System.Text.Encoding.ASCII.GetBytes($"P6\n{ancho} {alto}\n255\n");
        bw.Write(hdr);
        for (int r = 0; r < grid.GetLength(0); r++)
            for (int es = 0; es < escala; es++)
                for (int c = 0; c < grid.GetLength(1); c++)
                    for (int ec = 0; ec < escala; ec++)
                    {
                        var (R, G, B) = pal[(int)grid[r, c]];
                        bw.Write(R); bw.Write(G); bw.Write(B);
                    }
    }

    System.IO.File.WriteAllText(Path.Combine(dir, "convertir.sh"),
        "#!/bin/bash\n" +
        "ffmpeg -y -framerate 8 -i frame_%04d.ppm " +
        "-vf 'fps=8,scale=320:-1:flags=lanczos,split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse' " +
        "simulacion.gif\n" +
        "ffmpeg -y -framerate 10 -i frame_%04d.ppm -vf 'format=yuv420p' simulacion.mp4\n");

    Console.WriteLine($"  {frames.Count} frames PPM → {dir}/");
}
}
