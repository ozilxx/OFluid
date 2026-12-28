using System;
using System.IO;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: ExtensionApplication(typeof(OFluid.App))]

namespace OFluid
{
    /// <summary>Startup/diagnostic log in %TEMP%\ofluid.log (no AutoCAD dependency).</summary>
    public static class Log
    {
        public static void Write(string s)
        {
            try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "ofluid.log"), DateTime.Now.ToString("HH:mm:ss ") + s + Environment.NewLine); } catch { }
        }
    }

    public class App : IExtensionApplication
    {
        public static void Log(string s) => OFluid.Log.Write(s);

        public void Initialize()
        {
            try
            {
                Log("init: catalogues");
                Catalog.Load();
                Log($"init: {Catalog.Families.Count} families; settings");
                Settings.Load();
                Log("init: engine");
                Engine.Init();
                try { OfRibbon.Init(); } catch (System.Exception ex) { Log("ribbon: " + ex); }
                try { Palette.ShowOnStartup(); } catch (System.Exception ex) { Log("palette: " + ex); }
                Log("init: done");
                var ed = AcApp.DocumentManager.MdiActiveDocument?.Editor;
                ed?.WriteMessage($"\nOFluid 2.0 by Ozil - {Catalog.Families.Count} catalogues, {ValveCatalog.All.Count} valves loaded. Type OFLUID for the palette, OFDRAW to draw, OFBOQ for quantities.");
                if (!string.IsNullOrEmpty(Catalog.LoadReport)) ed?.WriteMessage("\nOFluid catalogue notes: " + Catalog.LoadReport);
            }
            catch (System.Exception ex)
            {
                Log("init failed: " + ex);
                AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\nOFluid failed to start: " + ex.Message);
            }
        }

        public void Terminate() { }
    }
}
