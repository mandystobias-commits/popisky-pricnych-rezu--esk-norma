using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;
using DBObject = Autodesk.AutoCAD.DatabaseServices.DBObject;

namespace PopiskyRezu
{
    // PR_POPISKY: draws slopes, widths, ditch dimensions and elevation marks into every section view.
    // Everything is computed from the corridor at the sample line's station, so after a corridor
    // change it is enough to run the command again: it erases its own layer and redraws.
    public class Popisky
    {
        const string LayerName = "C3D_PR-Popisky";
        const string ConfigName = "popisky_rezu.txt";

        static readonly string DefaultConfig =
            "# Nastavení příkazu PR_POPISKY. Řádky začínající # se ignorují.\r\n" +
            "# Výška textu v jednotkách výkresu (m).\r\n" +
            "vyska_textu=0.15\r\n" +
            "# Počet desetinných míst výškových kót.\r\n" +
            "desetinna_mista=3\r\n";

        // Slope links this command labels itself; a code set label on them would print the slope twice.
        static readonly string[] OwnSlopeCodes = { "Ballast", "Subballast", "Daylight", "Daylight_Cut", "Daylight_Fill", "Slope_Link" };

        class Pt { public double Off, El; public string[] Codes; }
        class Lk { public Pt A, B; public string[] Codes; public double Slope => Math.Abs(B.Off - A.Off) < 1e-9 ? double.PositiveInfinity : (B.El - A.El) / (B.Off - A.Off); }

#if TEST
        // Test build loaded next to the installed plugin, so it needs its own command name.
        [CommandMethod("PR_POPISKY_T")]
#else
        [CommandMethod("PR_POPISKY")]
#endif
        public void Run()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var log = new StringBuilder();
            var cfg = LoadConfig(db, log);
            double h = Num(cfg, "vyska_textu", 0.15);
            int done = 0, failed = 0;

            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var layerId = EnsureLayer(db, tr);
                    var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);

                    // Rerun = redraw: remove what an earlier run put on our layer.
                    int erased = 0;
                    foreach (ObjectId id in ms)
                    {
                        var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (e != null && e.LayerId == layerId) { e.UpgradeOpen(); e.Erase(); erased++; }
                    }
                    log.AppendLine("Smazáno starých popisků: " + erased);

                    var corridors = CivilApplication.ActiveDocument.CorridorCollection.Cast<ObjectId>()
                        .Select(id => (Corridor)tr.GetObject(id, OpenMode.ForRead)).ToList();
                    try { RemoveDuplicateSlopeLabels(corridors, tr, log); }
                    catch (System.Exception ex) { log.AppendLine("Sada stylů kódů: duplicitní sklony neodebrány (" + ex.Message + ")."); }

                    foreach (ObjectId id in ms)
                    {
                        if (id.ObjectClass.Name != "AeccDbGraphCrossSection") continue;
                        var sv = tr.GetObject(id, OpenMode.ForRead) as SectionView;
                        if (sv == null) continue;
                        try
                        {
                            var sl = (SampleLine)tr.GetObject(sv.SampleLineId, OpenMode.ForRead);
                            var geo = Geometry(corridors, sl, tr);
                            if (geo == null) { log.AppendLine(sv.Name + ": žádný koridor u staničení " + sl.Station.ToString("F2")); failed++; continue; }
                            Draw(sv, geo.Item1, geo.Item2, h, cfg, ms, tr, db, layerId);
                            done++;
                        }
                        catch (System.Exception ex) { log.AppendLine(sv.Name + ": CHYBA " + ex.Message); failed++; }
                    }
                    tr.Commit();
                }
            }
            catch (System.Exception ex) { log.AppendLine("CHYBA: " + ex); }

            log.Insert(0, "PR_POPISKY: popsáno řezů " + done + ", chyb " + failed + "\r\n");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(typeof(Popisky).Assembly.Location), "popisky_log.txt"), log.ToString(), Encoding.UTF8);
            ed.WriteMessage("\n" + log.ToString().Split('\n')[0] + "\n");
        }

        // PR_SMAZAT: erases everything PR_POPISKY drew (its layer only); code set style changes stay.
#if TEST
        [CommandMethod("PR_SMAZAT_T")]
#else
        [CommandMethod("PR_SMAZAT")]
#endif
        public void Erase()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            int erased = 0;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt.Has(LayerName))
                {
                    var layerId = lt[LayerName];
                    var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId id in ms)
                    {
                        var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (e != null && e.LayerId == layerId) { e.UpgradeOpen(); e.Erase(); erased++; }
                    }
                }
                tr.Commit();
            }
            doc.Editor.WriteMessage("\nPR_SMAZAT: smazáno popisků " + erased + "\n");
        }

        // Points and links of the corridor at the sample line's station (offset from track axis, real elevation).
        static Tuple<List<Pt>, List<Lk>> Geometry(List<Corridor> corridors, SampleLine sl, Transaction tr)
        {
            var group = (SampleLineGroup)tr.GetObject(sl.GroupId, OpenMode.ForRead);
            foreach (var cor in corridors)
            {
                foreach (var bl in cor.Baselines)
                {
                    if (bl.AlignmentId != group.ParentAlignmentId) continue;
                    var stations = bl.SortedStations();
                    double sta = stations.OrderBy(s => Math.Abs(s - sl.Station)).First();
                    if (Math.Abs(sta - sl.Station) > 0.05) continue;
                    var aa = bl.GetAppliedAssemblyAtStation(sta);
                    var pts = new List<Pt>();
                    var lks = new List<Lk>();
                    foreach (var sa in aa.GetAppliedSubassemblies())
                    {
                        foreach (var p in sa.Points)
                            pts.Add(new Pt { Off = p.StationOffsetElevationToBaseline.Y, El = p.XYZ.Z, Codes = p.CorridorCodes.ToArray() });
                        foreach (var l in sa.Links)
                        {
                            var cp = l.CalculatedPoints.ToList();
                            var a = cp.First(); var b = cp.Last();
                            lks.Add(new Lk
                            {
                                A = new Pt { Off = a.StationOffsetElevationToBaseline.Y, El = a.XYZ.Z },
                                B = new Pt { Off = b.StationOffsetElevationToBaseline.Y, El = b.XYZ.Z },
                                Codes = l.CorridorCodes.ToArray()
                            });
                        }
                    }
                    return Tuple.Create(pts, lks);
                }
            }
            return null;
        }

        static void Draw(SectionView sv, List<Pt> pts, List<Lk> lks, double h, Dictionary<string, string> cfg,
                         BlockTableRecord ms, Transaction tr, Database db, ObjectId layerId)
        {
            Func<double, double, Point3d> V = (off, el) =>
            {
                double x = 0, y = 0;
                sv.FindXYAtOffsetAndElevation(off, el, ref x, ref y);
                return new Point3d(x, y, 0);
            };
            // Everything drawn so far is remembered as boxes; later labels look for a spot that hits none of them
            // and, for elevation marks, none of the corridor links either.
            var boxes = new List<Extents3d>();
            RegisterViewTexts(sv, boxes);
            var segs = lks.Select(l => Tuple.Create(V(l.A.Off, l.A.El), V(l.B.Off, l.B.El))).ToList();
            Action<Entity> Add = e => { e.LayerId = layerId; ms.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); Register(e, boxes); };
            double gap = 0.15 * h;
            // ignoreX: thin vertical lines at this x (dimension extension lines from the same point) don't count.
            Func<double, double, double, double, bool, double, bool> Free = (x0, y0, x1, y1, withLinks, ignoreX) =>
            {
                foreach (var b in boxes)
                {
                    if (b.MaxPoint.X - b.MinPoint.X < 0.05 * h && Math.Abs(b.MinPoint.X - ignoreX) < 0.05 * h) continue;
                    if (b.MinPoint.X < x1 + gap && b.MaxPoint.X > x0 - gap && b.MinPoint.Y < y1 + gap && b.MaxPoint.Y > y0 - gap) return false;
                }
                return !withLinks || !segs.Any(s => SegmentHitsBox(s.Item1, s.Item2, x0 - gap, y0 - gap, x1 + gap, y1 + gap));
            };

            Func<string, int, Pt> P = (code, side) => pts
                .Where(p => p.Codes.Contains(code) && (side == 0 ? Math.Abs(p.Off) < 0.01 : Math.Sign(p.Off) == side))
                .OrderBy(p => Math.Abs(p.Off)).FirstOrDefault();

            var axis = P("CL_Track", 0) ?? new Pt { Off = 0, El = pts.Max(p => p.El) };

            // Dimensions go first: their place is fixed, the texts move around them.
            DrawDimensions(V, P, axis, h, db, Add);

            // Slopes 1:n on side slopes of ballast, subballast, ditch and daylight; collinear neighbours get one label.
            var steepCodes = new[] { "Ballast", "Subballast", "Slope_Link", "Daylight", "Daylight_Cut", "Daylight_Fill" };
            var labelled = new List<Lk>();
            foreach (var l in lks.Where(l => !l.Codes.Contains("Rail") && !l.Codes.Contains("Tie") && !l.Codes.Contains("Ditch"))
                                 .Where(l => l.Codes.Intersect(steepCodes).Any())
                                 .Where(l => !double.IsInfinity(l.Slope) && Math.Abs(l.Slope) > 0.25)
                                 .OrderBy(l => Math.Min(Math.Abs(l.A.Off), Math.Abs(l.B.Off))))
            {
                if (labelled.Any(o => Touches(o, l) && Math.Abs(Math.Abs(o.Slope) - Math.Abs(l.Slope)) < 0.01 * Math.Abs(l.Slope))) continue;
                labelled.Add(l);
                var a = V(l.A.Off, l.A.El); var b = V(l.B.Off, l.B.El);
                double ang = Readable(Math.Atan2(b.Y - a.Y, b.X - a.X));
                var u = new Vector3d(Math.Cos(ang), Math.Sin(ang), 0);
                var n = new Vector3d(-Math.Sin(ang), Math.Cos(ang), 0);
                string s = "1:" + Fmt(1 / Math.Abs(l.Slope));
                double w = 0.8 * h * s.Length;
                // Along the link from the middle outwards, above the link first, then below it;
                // on a short link with no room, further away from it.
                Point3d pos = Point3d.Origin; int side = 1; bool found = false;
                foreach (var off in new[] { 0.4, 1.4, 2.4, 3.4 })
                foreach (var t in new[] { 0.5, 0.35, 0.65, 0.2, 0.8 })
                {
                    if (found) break;
                    foreach (var sd in new[] { 1, -1 })
                    {
                        var c = a + (b - a) * t + n * (sd * off * h);
                        var corners = new[] { c - u * (w / 2), c + u * (w / 2), c - u * (w / 2) + n * (sd * h), c + u * (w / 2) + n * (sd * h) };
                        if (!Free(corners.Min(q => q.X), corners.Min(q => q.Y), corners.Max(q => q.X), corners.Max(q => q.Y), false, double.NaN)) continue;
                        // Corridor links checked in the text's own frame, so the slanted link it labels doesn't block it.
                        double ly0 = sd > 0 ? 0 : -h, ly1 = sd > 0 ? h : 0;
                        Func<Point3d, Point3d> L = q => new Point3d((q - c).DotProduct(u), (q - c).DotProduct(n), 0);
                        if (segs.Any(sg => SegmentHitsBox(L(sg.Item1), L(sg.Item2), -w / 2 - gap, ly0 - gap, w / 2 + gap, ly1 + gap))) continue;
                        pos = c; side = sd; found = true; break;
                    }
                    if (found) break;
                }
                if (!found) pos = a + (b - a) * 0.5 + n * (0.4 * h);
                Add(Text(s, pos, h, ang, TextHorizontalMode.TextCenter, side > 0 ? TextVerticalMode.TextBottom : TextVerticalMode.TextTop, db));
            }

            // Formation (zemní pláň) cross fall in % with an arrow pointing downhill.
            foreach (var l in lks.Where(l => l.Codes.Contains("SubBase") && !double.IsInfinity(l.Slope) && Math.Abs(l.Slope) > 0.001))
            {
                bool downRight = (l.B.El - l.A.El) / (l.B.Off - l.A.Off) < 0;
                // Text and arrow sit on the nearest flat layer above the formation (top of the subballast);
                // without one, under the formation line.
                double midOff = (l.A.Off + l.B.Off) / 2, midEl = (l.A.El + l.B.El) / 2;
                var above = lks.Where(k => k != l && !k.Codes.Contains("Rail") && !k.Codes.Contains("Tie"))
                               .Where(k => !double.IsInfinity(k.Slope) && Math.Abs(k.Slope) < 0.25)
                               .Where(k => Math.Min(k.A.Off, k.B.Off) <= midOff && Math.Max(k.A.Off, k.B.Off) >= midOff)
                               .Select(k => k.A.El + k.Slope * (midOff - k.A.Off))
                               .Where(el => el > midEl + 0.01).OrderBy(el => el).ToList();
                var mid = V(midOff, above.Count > 0 ? above[0] : midEl);
                double ty = above.Count > 0 ? 1.0 * h : -1.9 * h, ay = mid.Y + (above.Count > 0 ? 0.6 * h : -2.3 * h);
                Add(Text(Fmt(Math.Abs(l.Slope) * 100) + "%", mid + new Vector3d(0, ty, 0), h, 0, TextHorizontalMode.TextCenter, TextVerticalMode.TextBottom, db));
                double dir = downRight ? 1 : -1;
                var pl = new Polyline();
                pl.AddVertexAt(0, new Point2d(mid.X - dir * 1.5 * h, ay), 0, 0, 0);
                pl.AddVertexAt(1, new Point2d(mid.X + dir * 0.9 * h, ay), 0, 0.35 * h, 0);
                pl.AddVertexAt(2, new Point2d(mid.X + dir * 1.5 * h, ay), 0, 0, 0);
                Add(pl);
            }

            // Elevation marks: top of rail in the axis, ballast top edge, formation edge, ditch bottom.
            // Each one tries a longer leader and the other side until shelf and text are clear.
            int dec = (int)Num(cfg, "desetinna_mista", 3);
            Action<Pt, double, string, int> Elev = (p, off, prefix, pref) =>
            {
                var v = V(off, p.El);
                string text = prefix + p.El.ToString("+0." + new string('0', dec) + ";-0." + new string('0', dec), CultureInfo.InvariantCulture);
                double len = ShelfLength(text, h), lead = 2.5 * h; int dir = pref; bool found = false;
                for (double L = 2.5 * h; L <= 15 * h && !found; L += 0.75 * h)
                    foreach (var d in new[] { pref, -pref })
                    {
                        bool shelf = Free(Math.Min(v.X, v.X + d * len), v.Y + L - 0.1 * h, Math.Max(v.X, v.X + d * len), v.Y + L + 1.3 * h, true, v.X);
                        bool leader = Free(v.X - 0.05 * h, v.Y + 0.9 * h, v.X + 0.05 * h, v.Y + L, false, v.X);
                        if (shelf && leader) { lead = L; dir = d; found = true; break; }
                    }
                foreach (var e in ElevationMark(v, text, dir, lead, h, db)) Add(e);
            };
            foreach (var side in new[] { -1, 1 })
            {
                var din = P("Ditch_In", side); var dout = P("Ditch_Out", side);
                if (din != null && dout != null) Elev(din, (din.Off + dout.Off) / 2, "", side);
                var ts = P("Top_Edge_Subballast", side);
                if (ts != null) Elev(ts, ts.Off, "", side);
                var tb = P("Top_Edge_Ballast", side);
                if (tb != null) Elev(tb, tb.Off, "", side);
            }
            Elev(axis, axis.Off, "TK ", -1);
        }

        static void DrawDimensions(Func<double, double, Point3d> V, Func<string, int, Pt> P, Pt axis, double h, Database db, Action<Entity> Add)
        {
            // Widths from the track axis: ballast top edge (1700) and subballast top edge (3000).
            var top = V(axis.Off, axis.El);
            int row = 0;
            foreach (var code in new[] { "Top_Edge_Ballast", "Top_Edge_Subballast" })
            {
                row++;
                foreach (var side in new[] { -1, 1 })
                {
                    var p = P(code, side);
                    if (p == null) continue;
                    var e = V(p.Off, p.El);
                    Add(Dim(new Point3d(top.X, top.Y, 0), e, new Point3d(top.X, top.Y + (2.5 + 2.5 * row) * h, 0), 0, Math.Abs(p.Off - axis.Off), h, db));
                }
            }
        }

        static double ShelfLength(string text, double h) => 0.8 * h * text.Length + 0.4 * h;

        // Remembers where an entity sits; a dimension is split into its pieces so the empty space between
        // its extension lines stays usable.
        static void Register(Entity e, List<Extents3d> boxes)
        {
            try
            {
                if (e is RotatedDimension d)
                {
                    // Built from the definition points: a new dimension has no block to explode yet.
                    var p1 = d.XLine1Point; var p2 = d.XLine2Point; var dl = d.DimLinePoint; double t = d.Dimtxt;
                    double w = 0.75 * t * d.DimensionText.Length;
                    Func<double, double, double, double, Extents3d> B = (x0, y0, x1, y1) =>
                        new Extents3d(new Point3d(Math.Min(x0, x1), Math.Min(y0, y1), 0), new Point3d(Math.Max(x0, x1), Math.Max(y0, y1), 0));
                    if (Math.Abs(d.Rotation) < 1e-6)
                    {
                        boxes.Add(B(p1.X, p1.Y, p1.X, dl.Y)); boxes.Add(B(p2.X, p2.Y, p2.X, dl.Y)); boxes.Add(B(p1.X, dl.Y, p2.X, dl.Y));
                        double cx = (p1.X + p2.X) / 2;
                        boxes.Add(B(cx - w / 2, dl.Y, cx + w / 2, dl.Y + 1.4 * t));
                    }
                    else
                    {
                        boxes.Add(B(p1.X, p1.Y, dl.X, p1.Y)); boxes.Add(B(p2.X, p2.Y, dl.X, p2.Y)); boxes.Add(B(dl.X, p1.Y, dl.X, p2.Y));
                        double cy = (p1.Y + p2.Y) / 2;
                        boxes.Add(B(dl.X - 1.4 * t, cy - w / 2, dl.X, cy + w / 2));
                    }
                    return;
                }
                boxes.Add(e.GeometricExtents);
            }
            catch { }
        }

        // Texts of the section view itself (band values, grid elevations) so labels keep clear of them.
        static void RegisterViewTexts(Entity view, List<Extents3d> boxes, int depth = 0)
        {
            if (depth > 3) return;
            var parts = new DBObjectCollection();
            try { view.Explode(parts); } catch { return; }
            foreach (DBObject o in parts)
            {
                if (o is DBText || o is MText) { try { boxes.Add(((Entity)o).GeometricExtents); } catch { } }
                else if (o is BlockReference br) RegisterViewTexts(br, boxes, depth + 1);
                o.Dispose();
            }
        }

        // Liang-Barsky clip of segment a-b against the box.
        static bool SegmentHitsBox(Point3d a, Point3d b, double x0, double y0, double x1, double y1)
        {
            double t0 = 0, t1 = 1, dx = b.X - a.X, dy = b.Y - a.Y;
            var p = new[] { -dx, dx, -dy, dy };
            var q = new[] { a.X - x0, x1 - a.X, a.Y - y0, y1 - a.Y };
            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(p[i]) < 1e-12) { if (q[i] < 0) return false; continue; }
                double r = q[i] / p[i];
                if (p[i] < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
                else { if (r < t0) return false; if (r < t1) t1 = r; }
            }
            return true;
        }

        // Vertical leader ending in an open V ("kačena") on the point, a shelf line at its top extending in direction dir,
        // value above the shelf.
        static IEnumerable<Entity> ElevationMark(Point3d p, string text, int dir, double lead, double h, Database db)
        {
            double v = 0.45 * h;
            yield return new Line(new Point3d(p.X - v, p.Y + v, 0), p);
            yield return new Line(p, new Point3d(p.X + v, p.Y + v, 0));
            yield return new Line(p, new Point3d(p.X, p.Y + lead, 0));
            double len = ShelfLength(text, h);
            yield return new Line(new Point3d(p.X, p.Y + lead, 0), new Point3d(p.X + dir * len, p.Y + lead, 0));
            var at = new Point3d(p.X + dir * 0.2 * h, p.Y + lead + 0.15 * h, 0);
            yield return Text(text, at, h, 0, dir > 0 ? TextHorizontalMode.TextLeft : TextHorizontalMode.TextRight, TextVerticalMode.TextBottom, db);
        }

        // The command labels these slopes itself, so a code set label on the same links is removed.
        // Previous values go to the log so the change can be undone in the code set style editor.
        // Section views may use a different code set than the corridor, so every code set in the drawing is checked.
        static void RemoveDuplicateSlopeLabels(List<Corridor> corridors, Transaction tr, StringBuilder log)
        {
            var kindProp = typeof(Autodesk.Civil.DatabaseServices.Styles.CodeSetStyle).GetProperty("SubentityStyleType");
            if (kindProp == null) { log.AppendLine("Sada stylů kódů: nelze zjistit, duplicitní sklony neodebrány."); return; }
            foreach (ObjectId csId in CivilApplication.ActiveDocument.Styles.CodeSetStyles)
            {
                var cs = (Autodesk.Civil.DatabaseServices.Styles.CodeSetStyle)tr.GetObject(csId, OpenMode.ForWrite);
                var original = kindProp.GetValue(cs);
                kindProp.SetValue(cs, Enum.Parse(kindProp.PropertyType, "LinkType"));
                foreach (Autodesk.Civil.DatabaseServices.Styles.CodeSetStyleItem it in cs)
                {
                    if (it.LabelStyleId.IsNull) continue;
                    if (!OwnSlopeCodes.Contains(it.Code)) { log.AppendLine("Sada stylů kódů '" + cs.Name + "': spoj " + it.Code + " má popisek '" + it.LabelStyleName + "' (ponechán)."); continue; }
                    log.AppendLine("Sada stylů kódů '" + cs.Name + "': u spoje " + it.Code + " odebrán popisek '" + it.LabelStyleName + "' (sklon kreslí PR_POPISKY).");
                    it.LabelStyleId = ObjectId.Null;
                }
                kindProp.SetValue(cs, original);
            }
        }

        static bool Touches(Lk a, Lk b)
        {
            Func<Pt, Pt, bool> eq = (p, q) => Math.Abs(p.Off - q.Off) < 1e-4 && Math.Abs(p.El - q.El) < 1e-4;
            return eq(a.A, b.A) || eq(a.A, b.B) || eq(a.B, b.A) || eq(a.B, b.B);
        }

        static double Readable(double a)
        {
            if (a > Math.PI / 2) a -= Math.PI;
            if (a < -Math.PI / 2) a += Math.PI;
            return a;
        }

        static string Fmt(double v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);

        static DBText Text(string s, Point3d p, double h, double rot, TextHorizontalMode hm, TextVerticalMode vm, Database db)
        {
            var t = new DBText { TextString = s, Height = h, Rotation = rot, TextStyleId = db.Textstyle, HorizontalMode = hm, VerticalMode = vm };
            t.Position = p;
            t.AlignmentPoint = p;
            t.AdjustAlignment(db);
            return t;
        }

        // Dimension drawn on the view geometry, text overridden with the real length in mm
        // (the section view may be vertically exaggerated).
        static RotatedDimension Dim(Point3d p1, Point3d p2, Point3d dimLine, double rot, double lengthM, double h, Database db)
        {
            var d = new RotatedDimension(rot, p1, p2, dimLine, Math.Round(lengthM * 1000).ToString(CultureInfo.InvariantCulture), db.Dimstyle);
            d.Dimscale = 1;
            d.Dimtxt = 0.9 * h;
            d.Dimasz = 0.6 * h;
            d.Dimtsz = 0.4 * h;
            d.Dimexe = 0.4 * h;
            d.Dimexo = 0.3 * h;
            d.Dimgap = 0.2 * h;
            d.Dimtad = 1;
            d.Dimtih = false;
            d.Dimtoh = false;
            return d;
        }

        static ObjectId EnsureLayer(Database db, Transaction tr)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(LayerName)) return lt[LayerName];
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord { Name = LayerName, Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 7) };
            var id = lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
            return id;
        }

        // Settings live next to the drawing so each project can have its own texts.
        static Dictionary<string, string> LoadConfig(Database db, StringBuilder log)
        {
            var dir = Path.GetDirectoryName(db.Filename);
            var path = Path.Combine(string.IsNullOrEmpty(dir) ? Path.GetDirectoryName(typeof(Popisky).Assembly.Location) : dir, ConfigName);
            if (!File.Exists(path)) { File.WriteAllText(path, DefaultConfig, new UTF8Encoding(true)); log.AppendLine("Vytvořeno nastavení: " + path); }
            else log.AppendLine("Nastavení: " + path);
            var cfg = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                int i = t.IndexOf('=');
                if (i > 0) cfg[t.Substring(0, i).Trim()] = t.Substring(i + 1).Trim();
            }
            return cfg;
        }

        static string Str(Dictionary<string, string> c, string k, string d) => c.TryGetValue(k, out var v) ? v : d;
        static double Num(Dictionary<string, string> c, string k, double d) =>
            c.TryGetValue(k, out var v) && double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : d;
    }
}
