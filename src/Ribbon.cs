using System;
using System.Windows.Input;
using Autodesk.Windows;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace OFluid
{
    /// <summary>"OFluid" ribbon tab with the main tools.</summary>
    public static class OfRibbon
    {
        const string TabId = "OFLUID_TAB";

        public static void Init()
        {
            if (ComponentManager.Ribbon != null) Build();
            else ComponentManager.ItemInitialized += OnItemInitialized;
        }

        static void OnItemInitialized(object sender, RibbonItemEventArgs e)
        {
            if (ComponentManager.Ribbon == null) return;
            ComponentManager.ItemInitialized -= OnItemInitialized;
            Build();
        }

        class Cmd : ICommand
        {
            public event EventHandler CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object p) => true;
            public void Execute(object p)
            {
                if (p is RibbonButton b && b.CommandParameter is string c)
                    AcApp.DocumentManager.MdiActiveDocument?.SendStringToExecute("\x03\x03" + c + " ", true, false, false);
            }
        }

        static readonly System.Windows.Media.Color IconColor = System.Windows.Media.Color.FromRgb(0x3B, 0x9C, 0xF5);

        static RibbonButton Btn(string text, string cmd, string tip, string icon) => new()
        {
            Text = text, ShowText = true, ShowImage = true, CommandParameter = cmd, CommandHandler = new Cmd(),
            ToolTip = tip, Size = RibbonItemSize.Large, Orientation = System.Windows.Controls.Orientation.Vertical,
            LargeImage = Icons.Image(icon, IconColor), Image = Icons.Image(icon, IconColor),
        };

        static RibbonPanel Panel(string title, params RibbonButton[] buttons)
        {
            var src = new RibbonPanelSource { Title = title };
            for (int i = 0; i < buttons.Length; i++)
            {
                src.Items.Add(buttons[i]);
            }
            return new RibbonPanel { Source = src };
        }

        static void Build()
        {
            var ribbon = ComponentManager.Ribbon;
            if (ribbon == null || ribbon.FindTab(TabId) != null) return;
            var tab = new RibbonTab { Title = "OFluid", Id = TabId };
            tab.Panels.Add(Panel("Palette", Btn("OFluid Palette", "OFLUID", "Show the docked OFluid palette", "palette"), Btn("Settings", "OFSET", "Discipline, system, material, size", "settings")));
            tab.Panels.Add(Panel("Draw", Btn("Draw", "OFDRAW", "Draw pipe / duct with real-size fittings", "draw"), Btn("Split", "OFSPLIT", "Split a run in two", "split"), Btn("Info", "OFINFO", "Show run data", "info")));
            tab.Panels.Add(Panel("Rise / Drop",
                Btn("Elbow Up", "OFELBOWUP", "Elbow up at run end", "elbowUp"), Btn("Elbow Down", "OFELBOWDOWN", "Elbow down at run end", "elbowDown"), Btn("Remove", "OFVREMOVE", "Remove nearest rise/drop", "remove"),
                Btn("Tee Up", "OFTEEUP", "Tee up on a run", "teeUp"), Btn("Tee Down", "OFTEEDOWN", "Tee down on a run", "teeDown"),
                Btn("Riser Tee", "OFRISERTEE", "Vertical tee: riser up and down, pipe as branch", "riserTee")));
            tab.Panels.Add(Panel("Valves", Btn("Valve", "OFVALVE", "Insert valves / dampers on runs", "valve")));
            tab.Panels.Add(Panel("Modify", Btn("Size", "OFSIZE", "Change size", "size"), Btn("System", "OFSYSTEM", "Change system", "system"), Btn("Tag", "OFTAG", "Tag on/off/suffix", "tag"), Btn("Rebuild", "OFREGEN", "Rebuild all", "rebuild")));
            ribbon.Tabs.Add(tab);
        }
    }
}
