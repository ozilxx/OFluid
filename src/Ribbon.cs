using System;
using System.Windows.Input;
using Autodesk.Windows;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace OFluid
{
    /// <summary>"OFluid" AutoCAD ribbon tab styled with the OFluid mark and colour palette.</summary>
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

        static readonly System.Windows.Media.Color CreamIcon = OzilTheme.ColorCream;
        static readonly System.Windows.Media.Color InkLightIcon = OzilTheme.ColorInkLight;

        static RibbonButton Btn(string text, string cmd, string tip, string icon, bool accent = false) => new()
        {
            Text = text, ShowText = true, ShowImage = true, CommandParameter = cmd, CommandHandler = new Cmd(),
            ToolTip = tip, Size = RibbonItemSize.Large, Orientation = System.Windows.Controls.Orientation.Vertical,
            LargeImage = icon == "ofluidMark" ? Icons.OFluidMarkImage() : Icons.Image(icon, accent ? InkLightIcon : CreamIcon),
            Image = icon == "ofluidMark" ? Icons.OFluidMarkImage() : Icons.Image(icon, accent ? InkLightIcon : CreamIcon),
        };

        static RibbonPanel Panel(string title, params RibbonButton[] buttons)
        {
            var src = new RibbonPanelSource { Title = title };
            foreach (var b in buttons) src.Items.Add(b);
            return new RibbonPanel { Source = src };
        }

        static void Build()
        {
            var ribbon = ComponentManager.Ribbon;
            if (ribbon == null || ribbon.FindTab(TabId) != null) return;
            var tab = new RibbonTab { Title = "OFluid", Id = TabId };

            tab.Panels.Add(Panel("OFluid",
                Btn("Palette", "OFLUID", "Show the docked OFluid palette", "ofluidMark"),
                Btn("Settings", "OFSET", "Discipline, system, material, size", "settings"),
                Btn("Units", "OFUNITS", "Drawing units and plot scale", "units")));

            tab.Panels.Add(Panel("Draw",
                Btn("Draw", "OFDRAW", "Draw pipe or duct with live preview", "draw", accent: true),
                Btn("Convert", "OFCONVERT", "Convert lines and polylines to runs", "convert"),
                Btn("Parallel", "OFMULTI", "Draw parallel rack of runs", "parallel"),
                Btn("Flex Duct", "OFFLEX", "Draw corrugated flexible duct", "flex"),
                Btn("Match", "OFMATCH", "Match run properties", "match")));

            tab.Panels.Add(Panel("Route",
                Btn("Join", "OFJOIN", "Join two open ends (elbow or bridge)", "join"),
                Btn("Offset", "OFOFFSET", "45/90 deg plan offset or vertical jump", "offset"),
                Btn("Crossing", "OFBREAK", "Break lower crossing run as hidden", "crossing"),
                Btn("Split", "OFSPLIT", "Split a run in two", "split"),
                Btn("Flip", "OFFLIP", "Flip valve, elbow, shoe, or reducer", "flip")));

            tab.Panels.Add(Panel("Rise / Drop",
                Btn("Elbow Up", "OFELBOWUP", "Elbow up at run end", "elbowUp"),
                Btn("Elbow Down", "OFELBOWDOWN", "Elbow down at run end", "elbowDown"),
                Btn("Tee Up", "OFTEEUP", "Tee up on a run", "teeUp"),
                Btn("Tee Down", "OFTEEDOWN", "Tee down on a run", "teeDown"),
                Btn("Riser Tee", "OFRISERTEE", "Vertical riser tee (up and down)", "riserTee"),
                Btn("End Cap", "OFCAP", "Toggle end cap or blind flange", "cap"),
                Btn("Remove", "OFVREMOVE", "Remove nearest rise/drop, cap, or valve", "remove")));

            tab.Panels.Add(Panel("Valves",
                Btn("Valve", "OFVALVE", "Insert valves or dampers on runs", "valve")));

            tab.Panels.Add(Panel("Modify & BOQ",
                Btn("Size", "OFSIZE", "Change size", "size"),
                Btn("System", "OFSYSTEM", "Change system", "system"),
                Btn("Elev / Ins", "OFELEV", "Set elevation, slope, and insulation", "elev"),
                Btn("Tag", "OFTAG", "Tag on/off/suffix/MLeader", "tag"),
                Btn("BOQ", "OFBOQ", "Export Bill of Quantities (Table / Excel .xlsx / CSV)", "boq"),
                Btn("QA Check", "OFCHECK", "Check drawing for conflicts, near-misses, overlaps", "check"),
                Btn("Grey Arch", "OFGREY", "Grey architecture layers (with restore)", "grey"),
                Btn("Info", "OFINFO", "Show run data", "info"),
                Btn("Rebuild", "OFREGEN", "Rebuild all runs", "rebuild")));

            ribbon.Tabs.Add(tab);
        }
    }
}
