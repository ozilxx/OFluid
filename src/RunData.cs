using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;

namespace OFluid
{
    public class ValveEvt
    {
        public double Dist;         // distance of the valve centre along the run (mm)
        public string Type;         // ValveType id
        public string Flags = "";   // "" | "F" (flip flow 180) | "M" (mirror actuator side) | "FM"
    }

    public class TeeEvt
    {
        public double Dist;   // distance along the run centreline from its start (mm)
        public VEvt Kind;     // Up = tee up, Down = tee down
    }

    /// <summary>
    /// Data of one OFluid run. A run is a centreline LWPolyline (the "path") carrying this
    /// data as XData. Everything else (pipe/duct outlines, fittings, insulation, tag) is generated
    /// from it and re-generated automatically whenever the path changes.
    /// </summary>
    public class RunData
    {
        public const string App = "OFLUID";
        public string FamilyId = "PPR";
        public string SizeKey = "25";
        public string System = "CW";
        public VEvt StartEvt;
        public VEvt EndEvt;
        public bool Tag;
        public string Suffix = "";
        public List<TeeEvt> Tees = new();
        public List<ValveEvt> Valves = new();

        // v2 extended metadata (stored in XData slot [11] + optional chunk continuations for full backwards compatibility)
        public int SchemaVersion = 21;
        public double? Elevation;           // metres (e.g. +3.10)
        public string ElevRef = "BOD";      // BOD | COD | TOD | BOP | COP | TOP | IL
        public double Slope;                // percent (e.g. 1.0 = 1%)
        public double InsulationMm;         // insulation thickness per side (mm)
        public string Align = "C";          // reducer/transition alignment: C | L | R
        public bool MiteredElbow;           // rect duct square elbow with turning vanes
        public bool FlipFlow;               // flip duct shoe / drainage wye flow direction
        public bool UseMLeader;             // render tag as MLeader instead of MText
        public bool IsFlex;                 // corrugated flexible duct run
        public double StartRiseM;           // recorded vertical rise/drop height at port 0 (m)
        public double EndRiseM;             // recorded vertical rise/drop height at port 1 (m)
        public List<(int seg, double a, double b)> Breaks = new(); // crossing break intervals (mm along seg)
        public Dictionary<string, string> UnknownExtras = new(StringComparer.OrdinalIgnoreCase);

        public static void EnsureApp(Database db, Transaction tr)
        {
            var rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (rat.Has(App)) return;
            rat.UpgradeOpen();
            var r = new RegAppTableRecord { Name = App };
            rat.Add(r);
            tr.AddNewlyCreatedDBObject(r, true);
        }

        public static bool IsPath(DBObject o)
        {
            if (o is not Polyline) return false;
            using var rb = o.GetXDataForApplication(App);
            if (rb == null) return false;
            var a = rb.AsArray();
            return a.Length > 1 && (a[1].Value as string) == "PATH";
        }

        /// <summary>Returns the handle of the run a generated entity belongs to, or null.</summary>
        public static string GenOwner(DBObject o)
        {
            using var rb = o.GetXDataForApplication(App);
            if (rb == null) return null;
            var a = rb.AsArray();
            if (a.Length > 2 && (a[1].Value as string) == "GEN") return a[2].Value as string;
            return null;
        }

        /// <summary>Role of a generated entity (PIPE, DUCT, FLEX, INS, ELBOW-90, TEE, CROSS, VALVE:GATE@500, TAG ...), or null.</summary>
        public static string GenRole(DBObject o)
        {
            using var rb = o.GetXDataForApplication(App);
            if (rb == null) return null;
            var a = rb.AsArray();
            if (a.Length > 3 && (a[1].Value as string) == "GEN") return a[3].Value as string;
            return null;
        }

        public static RunData Read(DBObject o)
        {
            using var rb = o.GetXDataForApplication(App);
            if (rb == null) return null;
            var a = rb.AsArray();
            if (a.Length < 9 || (a[1].Value as string) != "PATH") return null;
            var d = new RunData
            {
                FamilyId = a[2].Value as string,
                SizeKey = a[3].Value as string,
                System = a[4].Value as string,
                StartEvt = (VEvt)Convert.ToInt32(a[5].Value),
                EndEvt = (VEvt)Convert.ToInt32(a[6].Value),
                Tag = Convert.ToInt32(a[7].Value) != 0,
                Suffix = a[8].Value as string ?? "",
            };
            var teeParts = new List<string>();
            var valveParts = new List<string>();
            var extraParts = new List<string>();
            if (a.Length > 9 && a[9].Value is string t0) teeParts.Add(t0);
            if (a.Length > 10 && a[10].Value is string v0) valveParts.Add(v0);
            if (a.Length > 11 && a[11].Value is string e0) extraParts.Add(e0);
            for (int i = 12; i < a.Length; i++)
            {
                if (a[i].Value is not string chunk) continue;
                if (chunk.StartsWith("T+", StringComparison.Ordinal)) teeParts.Add(chunk.Substring(2));
                else if (chunk.StartsWith("V+", StringComparison.Ordinal)) valveParts.Add(chunk.Substring(2));
                else if (chunk.StartsWith("E+", StringComparison.Ordinal)) extraParts.Add(chunk.Substring(2));
            }

            string tees = GeometryMath.JoinStringChunks(teeParts);
            if (tees.Length > 0)
            {
                foreach (var t in tees.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = t.Split('|');
                    if (p.Length == 2 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double dd))
                        d.Tees.Add(new TeeEvt { Dist = dd, Kind = (VEvt)int.Parse(p[1], CultureInfo.InvariantCulture) });
                }
            }
            string vs = GeometryMath.JoinStringChunks(valveParts);
            if (vs.Length > 0)
            {
                foreach (var t in vs.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = t.Split('|');
                    if (p.Length >= 2 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double dd))
                        d.Valves.Add(new ValveEvt { Dist = dd, Type = p[1], Flags = p.Length >= 3 ? (p[2] ?? "") : "" });
                }
            }
            string extras = GeometryMath.JoinStringChunks(extraParts);
            if (extras.Length > 0)
            {
                var ex = GeometryMath.ParseExtras(extras);
                d.SchemaVersion = ex.SchemaVersion;
                d.Elevation = ex.Elevation;
                if (!string.IsNullOrEmpty(ex.ElevRef)) d.ElevRef = ex.ElevRef;
                d.Slope = ex.Slope;
                d.InsulationMm = ex.InsulationMm;
                d.Align = ex.Align;
                d.MiteredElbow = ex.MiteredElbow;
                d.FlipFlow = ex.FlipFlow;
                d.UseMLeader = ex.UseMLeader;
                d.IsFlex = ex.IsFlex;
                d.StartRiseM = ex.StartRiseM;
                d.EndRiseM = ex.EndRiseM;
                d.Breaks = ex.Breaks ?? new();
                d.UnknownExtras = ex.Unknown ?? new(StringComparer.OrdinalIgnoreCase);
            }
            return d;
        }

        public void Write(DBObject o)
        {
            string tees = string.Join(";", Tees.Select(t => t.Dist.ToString("0.###", CultureInfo.InvariantCulture) + "|" + (int)t.Kind));
            string valves = string.Join(";", Valves.Select(v =>
            {
                string s = v.Dist.ToString("0.###", CultureInfo.InvariantCulture) + "|" + v.Type;
                return string.IsNullOrEmpty(v.Flags) ? s : s + "|" + v.Flags;
            }));
            string extras = GeometryMath.FormatExtras(new RunExtras
            {
                SchemaVersion = SchemaVersion > 0 ? SchemaVersion : 21,
                Elevation = Elevation,
                ElevRef = ElevRef,
                Slope = Slope,
                InsulationMm = InsulationMm,
                Align = Align,
                MiteredElbow = MiteredElbow,
                FlipFlow = FlipFlow,
                UseMLeader = UseMLeader,
                IsFlex = IsFlex,
                StartRiseM = StartRiseM,
                EndRiseM = EndRiseM,
                Breaks = Breaks,
                Unknown = UnknownExtras,
            });
            var tc = GeometryMath.SplitStringChunks(tees, 200);
            var vc = GeometryMath.SplitStringChunks(valves, 200);
            var ec = GeometryMath.SplitStringChunks(extras, 200);
            var values = new List<TypedValue>
            {
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, App),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, "PATH"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, FamilyId ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, SizeKey ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, System ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)StartEvt),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)EndEvt),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)(Tag ? 1 : 0)),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, Suffix ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, tc[0]),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, vc[0]),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, ec[0]),
            };
            for (int k = 1; k < tc.Count; k++) values.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, "T+" + tc[k]));
            for (int k = 1; k < vc.Count; k++) values.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, "V+" + vc[k]));
            for (int k = 1; k < ec.Count; k++) values.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, "E+" + ec[k]));
            o.XData = new ResultBuffer(values.ToArray());
        }

        public static void MarkGenerated(Entity e, Handle owner, string role)
        {
            e.XData = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, App),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, "GEN"),
                new TypedValue((int)DxfCode.ExtendedDataHandle, owner.ToString()),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, role));
        }

        public RunData Clone() => new RunData
        {
            FamilyId = FamilyId,
            SizeKey = SizeKey,
            System = System,
            StartEvt = StartEvt,
            EndEvt = EndEvt,
            Tag = Tag,
            Suffix = Suffix,
            Tees = Tees.Select(t => new TeeEvt { Dist = t.Dist, Kind = t.Kind }).ToList(),
            Valves = Valves.Select(v => new ValveEvt { Dist = v.Dist, Type = v.Type, Flags = v.Flags }).ToList(),
            SchemaVersion = SchemaVersion,
            Elevation = Elevation,
            ElevRef = ElevRef,
            Slope = Slope,
            InsulationMm = InsulationMm,
            Align = Align,
            MiteredElbow = MiteredElbow,
            FlipFlow = FlipFlow,
            UseMLeader = UseMLeader,
            IsFlex = IsFlex,
            StartRiseM = StartRiseM,
            EndRiseM = EndRiseM,
            Breaks = Breaks.Select(b => (b.seg, b.a, b.b)).ToList(),
            UnknownExtras = new Dictionary<string, string>(UnknownExtras, StringComparer.OrdinalIgnoreCase),
        };
    }
}
