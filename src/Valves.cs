using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OFluid.Json;

using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace OFluid
{
    public class ValveType
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("symbol")] public string Symbol { get; set; }
        [JsonPropertyName("families")] public List<string> Families { get; set; } = new();
        [JsonPropertyName("len")] public Dictionary<string, double> Len { get; set; } = new();
        [JsonPropertyName("factor")] public double Factor { get; set; } = 3;
        [JsonPropertyName("min")] public double Min { get; set; } = 60;

        /// <summary>Face-to-face length for a pipe/duct size.</summary>
        public double Length(Dims d)
        {
            if (Len.TryGetValue($"{d.Fam.Id}:{d.Key}", out var l)) return l;
            return Math.Max(Min, Factor * d.W);
        }
        public override string ToString() => Name;
    }

    public static class ValveCatalog
    {
        class FileModel { [JsonPropertyName("valves")] public List<ValveType> Valves { get; set; } = new(); }

        public static List<ValveType> All { get; private set; } = new();

        public static void Load(string catalogFolder)
        {
            try
            {
                var f = Path.Combine(catalogFolder, "Valves", "valves.json");
                All = File.Exists(f)
                    ? JsonSerializer.Deserialize<FileModel>(File.ReadAllText(f), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?.Valves ?? new()
                    : new();
            }
            catch (Exception ex) { All = new(); Log.Write("valves: " + ex.Message); }
        }

        public static ValveType Get(string id) => All.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));
        public static IEnumerable<ValveType> For(string familyId) => All.Where(v => v.Families.Contains(familyId));
    }

    public static partial class FittingGeo
    {
        /// <summary>Valve in plan, pipe along X, centred on the origin, face-to-face len.</summary>
        public static List<Entity> Valve(Dims d, ValveType vt, double len)
        {
            var e = new List<Entity>();
            double W = d.W, h = len / 2;
            bool duct = d.Fam.IsDuct;
            bool flanged = !duct && d.Style == "steel" && !d.Threaded && vt.Symbol is not ("butterfly" or "butterflyLever" or "butterflyMotor" or "wafercheck");
            bool grooved = !duct && d.Grooved && vt.Symbol == "butterfly";
            double df = W * 1.6 + 30;            // flange OD
            double tf = Math.Max(len * 0.06, 8);  // flange thickness

            void Ends()
            {
                if (duct) return;
                if (flanged)
                {
                    e.Add(Rect(-h, -df / 2, -h + tf, df / 2));
                    e.Add(Rect(h - tf, -df / 2, h, df / 2));
                }
                else if (grooved) { FaceDetail(e, d, new Point2d(-h, 0), new Vector2d(-1, 0)); FaceDetail(e, d, new Point2d(h, 0), new Vector2d(1, 0)); }
                else
                {
                    // threaded / union / fusion ends: hexagon flats
                    double el = Math.Max(len * 0.14, 6), ew = W * 1.35;
                    e.Add(Rect(-h, -ew / 2, -h + el, ew / 2));
                    e.Add(Rect(h - el, -ew / 2, h, ew / 2));
                    e.Add(L(-h + el * 0.5, -ew / 2, -h + el * 0.5, ew / 2));
                    e.Add(L(h - el * 0.5, -ew / 2, h - el * 0.5, ew / 2));
                }
            }
            double endL = duct ? 0 : flanged ? tf : Math.Max(len * 0.14, 6);

            void Body(double bw, double frac = 1.0)
            {
                double x = (h - endL) * frac;
                double c = Math.Min(bw * 0.18, x * 0.3);
                e.Add(Poly(true, new Point2d(-x, -bw / 2 + c), new Point2d(-x + c, -bw / 2), new Point2d(x - c, -bw / 2), new Point2d(x, -bw / 2 + c),
                                 new Point2d(x, bw / 2 - c), new Point2d(x - c, bw / 2), new Point2d(-x + c, bw / 2), new Point2d(-x, bw / 2 - c)));
            }
            void Wheel(Point2d c, double r)
            {
                e.Add(C(c, r)); e.Add(C(c, r * 0.82)); e.Add(C(c, r * 0.16));
                for (int i = 0; i < 3; i++)
                {
                    var v = Dir((90 + i * 120) * Deg);
                    e.Add(L(c + v * (r * 0.16), c + v * (r * 0.82)));
                }
            }
            void Arrow(double x0, double x1, double y = 0)
            {
                double ah = Math.Min((x1 - x0) * 0.3, W * 0.3);
                e.Add(L(x0, y, x1, y)); e.Add(L(x1, y, x1 - ah, y + ah * 0.5)); e.Add(L(x1, y, x1 - ah, y - ah * 0.5));
            }

            switch (vt.Symbol)
            {
                case "gate":
                    Ends(); Body(W * 1.45 + 6, 0.92);
                    Wheel(Point2d.Origin, Math.Max(h * 0.75, W * 0.75));
                    break;
                case "osy":
                    {
                        Ends(); Body(W * 1.45 + 6, 0.92);
                        double r = Math.Max(h * 0.8, W * 0.8);
                        e.Add(Rect(-r * 0.95, -W * 0.22, r * 0.95, W * 0.22));   // yoke
                        Wheel(Point2d.Origin, r);
                        e.Add(Rect(-W * 0.12, -W * 0.12, W * 0.12, W * 0.12));    // rising stem
                        break;
                    }
                case "globe":
                    Ends(); Body(W * 1.3 + 6, 0.92); e.Add(C(0, 0, W * 0.8 + 4));
                    Wheel(Point2d.Origin, Math.Max(h * 0.55, W * 0.6));
                    break;
                case "tripleDuty":
                    Ends(); Body(W * 1.4 + 6, 0.92);
                    Wheel(Point2d.Origin, Math.Max(h * 0.4, W * 0.55));
                    Arrow(-h * 0.7, -h * 0.2, -W * 0.45); Arrow(h * 0.2, h * 0.7, -W * 0.45);
                    break;
                case "ball":
                    {
                        Ends(); Body(W * 1.35 + 6, 0.92);
                        double lw = W * 0.18 + 4;
                        e.Add(Poly(true, (new Point2d(-h * 0.25, -lw / 2), 0), (new Point2d(h * 1.6, -lw / 2), 1), (new Point2d(h * 1.6, lw / 2), 0), (new Point2d(-h * 0.25, lw / 2), 0)));
                        e.Add(C(0, 0, lw * 0.9));
                        break;
                    }
                case "yseat":
                    {
                        Ends(); Body(W * 1.3 + 6, 0.92);
                        var u = Dir(45 * Deg);
                        e.Add(Rect(Point2d.Origin + u * (h * 0.55), u, h * 1.1, W * 0.75 + 4));
                        Wheel(Point2d.Origin + u * (h * 1.25), W * 0.5 + 4);
                        break;
                    }
                case "concealed":
                    Ends(); Body(W * 1.3 + 6, 0.92);
                    e.Add(Rect(-W * 1.1 - 8, -W * 1.1 - 8, W * 1.1 + 8, W * 1.1 + 8));
                    e.Add(C(0, 0, W * 0.5 + 4)); e.Add(C(0, 0, W * 0.2 + 2));
                    break;
                case "check":
                    Ends(); Body(W * 1.5 + 6, 0.92);
                    e.Add(Rect(-h * 0.45, -W * 0.55, h * 0.45, W * 0.55));        // bolted cover
                    Arrow(-h * 0.35, h * 0.35);
                    break;
                case "wafercheck":
                    e.Add(Rect(-h, -df / 2, h, df / 2));
                    e.Add(L(0, -df / 2, 0, df / 2));
                    e.Add(L(-h, 0, h, 0));
                    Arrow(h + 5, h + Math.Max(W * 0.6, 30));
                    break;
                case "butterfly":
                    {
                        Ends(); Body(W * 1.25 + 6, 0.8);
                        e.Add(L(0, -W * 0.62, 0, W * 0.62));                        // disc
                        double y0 = W * 0.65 + 4;
                        e.Add(Rect(-W * 0.14, y0, W * 0.14, y0 + W * 0.35));         // neck
                        double gy = y0 + W * 0.35, gw = Math.Max(W * 0.8, 50), gh = Math.Max(W * 0.5, 35);
                        e.Add(Rect(-gw / 2, gy, gw / 2, gy + gh));                   // gearbox
                        e.Add(Rect(gw / 2, gy + gh * 0.5 - Math.Max(W * 0.55, 40), gw / 2 + Math.Max(W * 0.08, 6), gy + gh * 0.5 + Math.Max(W * 0.55, 40))); // handwheel (edge on)
                        e.Add(L(gw / 2, gy + gh * 0.5, gw / 2 + Math.Max(W * 0.08, 6), gy + gh * 0.5));
                        e.Add(Rect(-gw / 2 - gw * 0.35, gy + gh * 0.2, -gw / 2, gy + gh * 0.8)); // tamper switch
                        break;
                    }
                case "butterflyLever":
                case "butterflyMotor":
                    {
                        e.Add(Rect(-h, -df / 2, h, df / 2));
                        e.Add(L(0, -df / 2, 0, df / 2));
                        double lug = df * 0.12;
                        e.Add(Rect(-h * 0.8, df / 2, h * 0.8, df / 2 + lug)); e.Add(Rect(-h * 0.8, -df / 2 - lug, h * 0.8, -df / 2));
                        if (vt.Symbol == "butterflyLever")
                        {
                            double lw = W * 0.12 + 4;
                            e.Add(Poly(true, (new Point2d(-W * 0.2, -lw / 2), 0), (new Point2d(W * 1.3, -lw / 2), 1), (new Point2d(W * 1.3, lw / 2), 0), (new Point2d(-W * 0.2, lw / 2), 0)));
                            e.Add(C(0, 0, lw));
                        }
                        else
                        {
                            double a = Math.Max(W * 0.9, 90);
                            e.Add(Rect(-a / 2, -a / 2, a / 2, a / 2));
                            e.Add(C(0, 0, a * 0.3));
                            e.Add(L(-a * 0.3, 0, a * 0.3, 0));
                        }
                        break;
                    }
                case "balancing":
                    Ends(); Body(W * 1.4 + 6, 0.92);
                    Wheel(Point2d.Origin, Math.Max(h * 0.45, W * 0.55));
                    e.Add(C(-h * 0.55, W * 0.55, Math.Max(W * 0.1, 4))); e.Add(C(h * 0.55, W * 0.55, Math.Max(W * 0.1, 4)));
                    break;
                case "strainer":
                    {
                        Ends(); Body(W * 1.3 + 6, 0.92);
                        var u = Dir(-45 * Deg);
                        e.Add(Rect(Point2d.Origin + u * (h * 0.6), u, h * 1.0, W * 0.9 + 4));
                        e.Add(Rect(Point2d.Origin + u * (h * 1.15), u, h * 0.12, W * 1.1 + 6));
                        break;
                    }
                case "flex":
                    {
                        Ends();
                        double a = h - endL, sag = W * 0.35, bul = -2 * sag / (2 * a);
                        e.Add(Poly(true, (new Point2d(-a, -W / 2), bul), (new Point2d(a, -W / 2), 0), (new Point2d(a, W / 2), bul), (new Point2d(-a, W / 2), 0)));
                        break;
                    }
                case "backwater":
                    e.Add(Rect(-h, -W * 0.75, h, W * 0.75));
                    e.Add(Rect(-h * 0.5, -W * 0.55, h * 0.5, W * 0.55));
                    e.Add(L(-h * 0.2, -W * 0.5, h * 0.2, W * 0.5));                 // flap
                    Arrow(-h * 0.9, -h * 0.55);
                    break;
                case "vcd":
                case "fireDamper":
                case "motorDamper":
                    {
                        double fw = W + (vt.Symbol == "fireDamper" ? 120 : 60);
                        e.Add(Rect(-h, -W / 2 - 30, h, W / 2 + 30));                // casing
                        if (vt.Symbol == "fireDamper")
                        {
                            e.Add(Rect(-25, -fw / 2, 25, fw / 2));                  // retaining angles
                            e.Add(L(-h, -W / 2, h, W / 2)); e.Add(L(-h, W / 2, h, -W / 2));
                            e.Add(C(0, 0, Math.Min(40, h * 0.3)));                  // fusible link
                        }
                        else
                        {
                            e.Add(L(-h * 0.35, -W / 2 + 10, h * 0.35, W / 2 - 10)); // blade
                            if (vt.Symbol == "vcd")
                            {
                                double y = W / 2 + 30;
                                e.Add(Poly(false, (new Point2d(-50, y), -0.4), (new Point2d(50, y), 0)));   // quadrant
                                e.Add(Rect(-8, y, 8, y + 90));                       // handle
                            }
                            else
                            {
                                double y = W / 2 + 30;
                                e.Add(Rect(-70, y, 70, y + 110));                    // actuator
                                e.Add(L(-70, y, 70, y + 110));
                            }
                        }
                        break;
                    }
                default:
                    Ends(); Body(W * 1.4 + 6, 0.92);
                    break;
            }
            return e;
        }
    }
}
