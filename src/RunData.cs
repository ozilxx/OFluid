using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;

namespace OFluid
{
    /// <summary>Vertical event: Up / Down = elbow or tee turning up/down; Both = riser tee (vertical run, one leg up one down).</summary>
    public enum VEvt { None = 0, Up = 1, Down = 2, Both = 3 }

    public class ValveEvt
    {
        public double Dist;   // distance of the valve centre along the run
        public string Type;   // ValveType id
    }

    public class TeeEvt
    {
        public double Dist;   // distance along the run centreline from its start
        public VEvt Kind;     // Up = tee up, Down = tee down
    }

    /// <summary>
    /// Data of one OFluid run. A run is a centreline LWPolyline (the "path") carrying this
    /// data as XData. Everything else (pipe/duct outlines, fittings, tag) is generated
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

        /// <summary>Role of a generated entity (PIPE, ELBOW, TEE-UP@1234.5, VALVE@500, TAG ...), or null.</summary>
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
            if (a.Length > 9 && a[9].Value is string tees && tees.Length > 0)
            {
                foreach (var t in tees.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = t.Split('|');
                    if (p.Length == 2 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double dd))
                        d.Tees.Add(new TeeEvt { Dist = dd, Kind = (VEvt)int.Parse(p[1], CultureInfo.InvariantCulture) });
                }
            }
            if (a.Length > 10 && a[10].Value is string vs && vs.Length > 0)
            {
                foreach (var t in vs.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = t.Split('|');
                    if (p.Length == 2 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double dd))
                        d.Valves.Add(new ValveEvt { Dist = dd, Type = p[1] });
                }
            }
            return d;
        }

        public void Write(DBObject o)
        {
            string tees = string.Join(";", Tees.Select(t => t.Dist.ToString("0.###", CultureInfo.InvariantCulture) + "|" + (int)t.Kind));
            string valves = string.Join(";", Valves.Select(v => v.Dist.ToString("0.###", CultureInfo.InvariantCulture) + "|" + v.Type));
            o.XData = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, App),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, "PATH"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, FamilyId ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, SizeKey ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, System ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)StartEvt),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)EndEvt),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)(Tag ? 1 : 0)),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, Suffix ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, tees),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, valves));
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
            FamilyId = FamilyId, SizeKey = SizeKey, System = System, StartEvt = StartEvt, EndEvt = EndEvt,
            Tag = Tag, Suffix = Suffix, Tees = Tees.Select(t => new TeeEvt { Dist = t.Dist, Kind = t.Kind }).ToList(),
            Valves = Valves.Select(v => new ValveEvt { Dist = v.Dist, Type = v.Type }).ToList()
        };
    }
}
