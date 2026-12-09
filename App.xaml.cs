using System.Windows;

namespace MoniteurPC;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Mode diagnostic : MoniteurPC.exe --dump <fichier>  -> liste tous les capteurs puis quitte.
        if (e.Args.Length >= 2 && e.Args[0] == "--dump")
        {
            try { Dumper.Run(e.Args[1]); }
            catch (Exception ex) { System.IO.File.WriteAllText(e.Args[1], "ERREUR: " + ex); }
            Shutdown();
            return;
        }

        // Mode ligne de commande : MoniteurPC.exe --clean <fichier>  -> libère la mémoire, écrit le résultat, quitte.
        if (e.Args.Length >= 2 && e.Args[0] == "--clean")
        {
            try
            {
                var r = MemoryCleaner.Clean();
                System.IO.File.WriteAllText(e.Args[1],
                    $"Libre avant: {r.FreeBeforeGB:0.00} Go | Libre après: {r.FreeAfterGB:0.00} Go | Libérés: {r.FreedGB:0.00} Go");
            }
            catch (Exception ex) { System.IO.File.WriteAllText(e.Args[1], "ERREUR: " + ex.Message); }
            Shutdown();
            return;
        }

        // Test : MoniteurPC.exe --fpstest <fichier> -> écoute les images affichées 8 s, liste les FPS, quitte.
        if (e.Args.Length >= 2 && e.Args[0] == "--fpstest")
        {
            string result;
            try
            {
                result = FrameCounter.SelfTest();
                using var r = new SensorReader();
                r.Read(); Thread.Sleep(1500);
                var s = r.Read();
                result += $"Puissance : CPU {s.CpuPower:0.0} W · GPU {s.GpuPower:0.0} W";
            }
            catch (Exception ex) { result = "ERREUR: " + ex; }
            System.IO.File.WriteAllText(e.Args[1], result);
            Shutdown();
            return;
        }

        // Test : MoniteurPC.exe --fantest <fichier> -> force 70 % pendant 8 s, mesure, puis rend la main au pilote.
        if (e.Args.Length >= 2 && e.Args[0] == "--fantest")
        {
            var log = new System.Text.StringBuilder();
            try
            {
                using var r = new SensorReader();
                var a = r.Read(); Thread.Sleep(1000); a = r.Read();
                log.AppendLine($"Avant  : {a.GpuFanPct:0} % / {a.GpuFanRpm:0} tr/min / pilotable={a.GpuFanControllable}");
                log.AppendLine($"Forcage 70 % accepte : {r.SetGpuFan(70)}");
                Thread.Sleep(8000);
                var b = r.Read();
                log.AppendLine($"Pendant: {b.GpuFanPct:0} % / {b.GpuFanRpm:0} tr/min");
                r.SetGpuFanAuto();
                Thread.Sleep(6000);
                var c = r.Read();
                log.AppendLine($"Apres retour Auto: {c.GpuFanPct:0} % / {c.GpuFanRpm:0} tr/min");
            }
            catch (Exception ex) { log.AppendLine("ERREUR: " + ex.Message); }
            System.IO.File.WriteAllText(e.Args[1], log.ToString());
            Shutdown();
            return;
        }

        // Une seule instance du widget à la fois.
        _mutex = new Mutex(true, "MoniteurPC.Widget.SingleInstance", out bool isNew);
        if (!isNew) { Shutdown(); return; }

        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    private static Mutex? _mutex;
}
