using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace OFluid
{
    public sealed class SnapTarget
    {
        public Point3d Point;
        public string Label;
    }

    /// <summary>
    /// Interactive DrawJig for OFDRAW: live double-line preview at true drawing scale,
    /// insulation envelope, Justification (C/L/R + wall offset), and snap target marker.
    /// </summary>
    public sealed class RunDrawJig : DrawJig
    {
        readonly Point3d _baseWcs;
        readonly double _halfWidthDu;
        readonly double _insDu;
        readonly string _justify;
        readonly double _wallOffsetDu;
        readonly string _prompt;
        readonly string[] _keywords;
        readonly Func<Point3d, SnapTarget> _snapFunc;
        readonly double _uScale;
        readonly bool _hasBase;
        readonly Color _bodyColor;
        readonly Color _creamColor = Color.FromRgb(0xF2, 0xEB, 0xDF);
        readonly Color _inkLightColor = Color.FromRgb(0x5B, 0x86, 0xD6);

        public Point3d CurrentPointWcs { get; private set; }
        public string Keyword { get; private set; }
        public PromptStatus Status { get; private set; }

        public RunDrawJig(bool hasBase, Point3d baseWcs, Dims dims, double insMm, double uScale,
            string justify, double wallOffsetMm, uint sysRgb, string prompt, string[] keywords,
            Func<Point3d, SnapTarget> snapFunc)
        {
            _hasBase = hasBase;
            _baseWcs = baseWcs;
            _uScale = uScale;
            _halfWidthDu = (dims?.W ?? 50) * 0.5 * uScale;
            _insDu = Math.Max(0, insMm) * uScale;
            _justify = justify ?? "C";
            _wallOffsetDu = wallOffsetMm * uScale;
            _prompt = prompt;
            _keywords = keywords ?? Array.Empty<string>();
            _snapFunc = snapFunc;
            _bodyColor = Color.FromRgb((byte)((sysRgb >> 16) & 0xFF), (byte)((sysRgb >> 8) & 0xFF), (byte)(sysRgb & 0xFF));
            CurrentPointWcs = baseWcs;
        }

        public double LateralShiftDu()
        {
            double baseShift = _justify switch
            {
                "L" => -_halfWidthDu - _insDu,
                "R" => _halfWidthDu + _insDu,
                _ => 0,
            };
            return baseShift + (_justify == "L" ? -_wallOffsetDu : _justify == "R" ? _wallOffsetDu : 0);
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var opts = new JigPromptPointOptions(_prompt)
            {
                UserInputControls = UserInputControls.NullResponseAccepted | UserInputControls.Accept3dCoordinates,
            };
            foreach (var kw in _keywords) opts.Keywords.Add(kw);
            if (_hasBase)
            {
                opts.UseBasePoint = true;
                opts.BasePoint = _baseWcs;
                opts.Cursor = CursorType.RubberBand;
            }
            var res = prompts.AcquirePoint(opts);
            Status = res.Status;
            if (res.Status == PromptStatus.Keyword)
            {
                Keyword = res.StringResult;
                return SamplerStatus.OK;
            }
            if (res.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            if (res.Value.DistanceTo(CurrentPointWcs) < 1e-6 * _uScale) return SamplerStatus.NoChange;
            CurrentPointWcs = res.Value;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            var g = draw.Geometry;
            var snap = _snapFunc?.Invoke(CurrentPointWcs);
            var endWcs = snap != null ? snap.Point : CurrentPointWcs;

            if (_hasBase && endWcs.DistanceTo(_baseWcs) > 1e-4 * _uScale)
            {
                var v = endWcs - _baseWcs;
                var dir = new Vector2d(v.X, v.Y).GetNormal();
                var nrm = dir.GetPerpendicularVector();
                double shift = LateralShiftDu();
                var shiftVec = new Vector3d(nrm.X * shift, nrm.Y * shift, 0);
                var p0 = _baseWcs + shiftVec;
                var p1 = endWcs + shiftVec;

                var side = new Vector3d(nrm.X * _halfWidthDu, nrm.Y * _halfWidthDu, 0);
                draw.SubEntityTraits.Color = 0;
                draw.SubEntityTraits.TrueColor = new EntityColor(_bodyColor.Red, _bodyColor.Green, _bodyColor.Blue);
                g.WorldLine(p0 - side, p1 - side);
                g.WorldLine(p0 + side, p1 + side);
                g.WorldLine(p0 - side, p0 + side);
                g.WorldLine(p1 - side, p1 + side);

                // Insulation preview
                if (_insDu > 0)
                {
                    var iside = new Vector3d(nrm.X * (_halfWidthDu + _insDu), nrm.Y * (_halfWidthDu + _insDu), 0);
                    draw.SubEntityTraits.TrueColor = new EntityColor(0xA3, 0x9C, 0x93);
                    g.WorldLine(p0 - iside, p1 - iside);
                    g.WorldLine(p0 + iside, p1 + iside);
                }

                // Centreline preview
                draw.SubEntityTraits.TrueColor = new EntityColor(_creamColor.Red, _creamColor.Green, _creamColor.Blue);
                g.WorldLine(p0, p1);
            }

            // Live snap target marker (Ozil Ink Light ring + crosshair)
            if (snap != null)
            {
                double r = Math.Max(_halfWidthDu * 0.85, 35 * _uScale);
                draw.SubEntityTraits.TrueColor = new EntityColor(_inkLightColor.Red, _inkLightColor.Green, _inkLightColor.Blue);
                g.Circle(snap.Point, r, Vector3d.ZAxis);
                g.WorldLine(snap.Point - new Vector3d(r * 1.4, 0, 0), snap.Point + new Vector3d(r * 1.4, 0, 0));
                g.WorldLine(snap.Point - new Vector3d(0, r * 1.4, 0), snap.Point + new Vector3d(0, r * 1.4, 0));
            }

            return true;
        }
    }
}
