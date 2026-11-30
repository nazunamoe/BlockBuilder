using System;
using System.Collections.Generic;
using System.Linq;

namespace BlockBuilder.Core
{
    /// <summary>An empty spot the user clicked, and what surrounds it.</summary>
    public sealed class GapSite
    {
        public Vec2 At;
        /// <summary>Outlines the fill used; a lot must stay inside one of them.</summary>
        public List<List<Vec2>> Areas = new List<List<Vec2>>();
        /// <summary>Existing and planned roads.</summary>
        public List<RoadSegment> Roads = new List<RoadSegment>();
        /// <summary>Lots of the preview and existing buildings.</summary>
        public List<Obb> Blocked = new List<Obb>();
        /// <summary>Spots lots were taken out of: a lot lined up with one fits it exactly.</summary>
        public List<Obb> Vacated = new List<Obb>();
        /// <summary>Overlap the fill allows between lots, metres (custom density with Anarchy).</summary>
        public double OverlapSide;
        public double OverlapBack;
    }

    /// <summary>
    /// Picks a building for an empty spot: the largest lot size that fits there and covers the
    /// clicked point, and one item of that size at random by weight.
    /// </summary>
    public static class GapFill
    {
        private const double kFit = 0.01;
        /// <summary>Spacing of the positions tried along a curb besides the flush ones, metres.</summary>
        private const double kStep = 0.5;
        /// <summary>How much further than a lot's own size roads are looked at, metres.</summary>
        private const double kRoadReach = 150;
        /// <summary>A lot that needs a road has its front this close to the road's edge, metres.</summary>
        private const double kCurbReach = 3;

        public static bool TryPick(GapSite site, IEnumerable<PaletteItem> items, Random rng, out Placement lot)
        {
            lot = null;
            var usable = items.Where(i => i != null && i.Width > 0 && i.Depth > 0 && i.Weight > 0).ToList();
            if (usable.Count == 0)
            {
                return false;
            }

            var spot = new Spot(site, usable.Max(i => Math.Sqrt(i.Width * i.Width + i.Depth * i.Depth)));
            foreach (var sameArea in usable.GroupBy(i => Math.Round(i.Width * i.Depth)).OrderByDescending(g => g.Key))
            {
                var fitting = new List<(PaletteItem Item, Obb Box)>();
                // Fit depends only on the lot size, so each size is tested once.
                foreach (var size in sameArea.GroupBy(i => (i.Width, i.Depth, i.RequiresRoad)))
                {
                    if (spot.TryFit(size.Key.Width, size.Key.Depth, size.Key.RequiresRoad, out var box))
                    {
                        fitting.AddRange(size.Select(i => (i, box)));
                    }
                }

                if (fitting.Count == 0)
                {
                    continue;
                }

                double roll = rng.NextDouble() * fitting.Sum(f => f.Item.Weight);
                var chosen = fitting[fitting.Count - 1];
                foreach (var candidate in fitting)
                {
                    roll -= candidate.Item.Weight;
                    if (roll < 0)
                    {
                        chosen = candidate;
                        break;
                    }
                }

                lot = new Placement { ItemId = chosen.Item.Id, Box = chosen.Box };
                return true;
            }

            return false;
        }

        private sealed class Spot
        {
            private readonly GapSite m_Site;
            private readonly List<List<Vec2>> m_Areas;
            private readonly List<Obb> m_Blocked;
            private readonly List<Obb> m_Roads;
            private readonly List<RoadSegment> m_NearRoads;
            private readonly List<Frontage> m_Fronts = new List<Frontage>();

            public Spot(GapSite site, double largest)
            {
                m_Site = site;
                m_Areas = site.Areas.Select(a => Polygon.Normalize(a)).Where(a => a.Count >= 3).ToList();
                // Every candidate covers the click, so only things this close can touch one.
                m_Blocked = site.Blocked.Where(b => Vec2.Distance(b.Center, site.At) <= largest + Math.Sqrt(b.Width * b.Width + b.Depth * b.Depth)).ToList();
                m_NearRoads = site.Roads.Where(r => Segment.Distance(r.A, r.B, site.At, out _) <= largest + kRoadReach).ToList();
                m_Roads = m_NearRoads.Select(r => Obb.FromSegment(r.A, r.B, r.Width)).ToList();
                // The same curb lines the fill walks, so their ends are the area edges.
                foreach (var area in m_Areas)
                {
                    m_Fronts.AddRange(Frontage.Build(m_NearRoads, new List<PlannedRoad>(), area));
                }
            }

            public bool TryFit(double width, double depth, bool requiresRoad, out Obb fit)
            {
                foreach (var box in Candidates(width, depth, requiresRoad))
                {
                    if (Fits(box, requiresRoad))
                    {
                        fit = box;
                        return true;
                    }
                }

                fit = default;
                return false;
            }

            /// <summary>Positions to try, the tidiest first: a vacated spot, flush with a neighbour, then the rest.</summary>
            private IEnumerable<Obb> Candidates(double width, double depth, bool requiresRoad)
            {
                Vec2 at = m_Site.At;
                foreach (var v in m_Site.Vacated)
                {
                    if (!Polygon.PointInObb(v, at) || width > v.Width + kFit || depth > v.Depth + kFit)
                    {
                        continue;
                    }

                    // Front flush with the old front; against the side nearer the click first.
                    Vec2 center = v.Center + v.Forward * ((v.Depth - depth) / 2);
                    double half = Math.Max(0, (v.Width - width) / 2);
                    double clicked = Vec2.Dot(at - v.Center, v.Right);
                    double near = clicked < 0 ? -half : half;
                    foreach (double off in new[] { near, -near, 0, Math.Max(-half, Math.Min(half, clicked)) })
                    {
                        yield return new Obb(center + v.Right * off, v.Forward, width, depth);
                    }
                }

                foreach (var front in m_Fronts)
                {
                    if (front.Length + 1e-6 < width)
                    {
                        continue;
                    }

                    double s = front.Project(at, out double distance);
                    if (distance > depth + 1)
                    {
                        continue; // a lot on this curb cannot reach the click
                    }

                    // Start positions whose lot covers the clicked spot along the curb.
                    double min = Math.Max(0, s - width);
                    double max = Math.Min(s, front.Length - width);
                    if (max < min - kFit)
                    {
                        continue;
                    }

                    double middle = s - width / 2;
                    foreach (double start in Flush(front, width, min, max).OrderBy(x => Math.Abs(x - middle)))
                    {
                        yield return front.LotAt(start, width, depth);
                    }

                    yield return front.LotAt(Math.Max(min, Math.Min(max, middle)), width, depth);
                    for (double off = kStep; off <= width / 2 + kStep; off += kStep)
                    {
                        foreach (double start in new[] { middle - off, middle + off })
                        {
                            if (start >= min - kFit && start <= max + kFit)
                            {
                                yield return front.LotAt(Math.Max(0, start), width, depth);
                            }
                        }
                    }
                }

                if (requiresRoad)
                {
                    yield break;
                }

                // Parks and the like may sit away from a road, aligned like the fill's interior grid.
                foreach (var area in m_Areas)
                {
                    Vec2 u = Polygon.PrincipalAxis(area);
                    Vec2 v = u.Perp;
                    for (double du = 0; du <= width / 2; du += 1)
                    {
                        for (double dv = 0; dv <= depth / 2; dv += 1)
                        {
                            foreach (var (a, b) in new[] { (du, dv), (-du, dv), (du, -dv), (-du, -dv) })
                            {
                                yield return new Obb(at + u * a + v * b, v, width, depth);
                            }
                        }
                    }
                }
            }

            /// <summary>Start positions that put a lot flush with a neighbouring lot or an end of the curb.</summary>
            private List<double> Flush(Frontage front, double width, double min, double max)
            {
                var starts = new List<double>();
                void Add(double start)
                {
                    if (start >= min - kFit && start <= max + kFit)
                    {
                        starts.Add(Math.Max(0, Math.Min(front.Length - width, start)));
                    }
                }

                Add(0);
                Add(front.Length - width);
                foreach (var box in m_Blocked)
                {
                    Vec2 f = box.Center + box.Forward * (box.Depth / 2);
                    Vec2 r = box.Right * (box.Width / 2);
                    // The front corners give the exact edge on a straight road; all four cover bends.
                    foreach (var corners in new[] { new[] { f - r, f + r }, box.Corners() })
                    {
                        var along = corners.Select(c => front.Project(c, out _)).ToList();
                        // A little further out too: on a bend the projected edge is only approximate.
                        for (int k = 0; k <= 4; k++)
                        {
                            Add(along.Max() + k * 0.25);
                            Add(along.Min() - width - k * 0.25);
                        }
                    }
                }

                return starts;
            }

            private bool Fits(Obb box, bool requiresRoad)
            {
                if (!Polygon.PointInObb(box, m_Site.At) || (requiresRoad && !OnCurb(box)))
                {
                    return false;
                }

                if (!m_Areas.Any(a => Polygon.ContainsObb(a, box, kFit)) || m_Roads.Any(r => box.Overlaps(r, kFit)))
                {
                    return false;
                }

                // The fill lets a later lot overlap an earlier one while the later lot's inner part
                // stays clear, so either of two neighbours may be the one that reaches in.
                var inner = LayoutEngine.Inner(box, m_Site.OverlapSide, m_Site.OverlapBack);
                return !m_Blocked.Any(b => inner.Overlaps(b, kFit) && box.Overlaps(LayoutEngine.Inner(b, m_Site.OverlapSide, m_Site.OverlapBack), kFit));
            }

            private bool OnCurb(Obb box)
            {
                Vec2 front = box.Center + box.Forward * (box.Depth / 2);
                return m_NearRoads.Any(r => Segment.Distance(r.A, r.B, front, out _) - r.Width / 2 <= kCurbReach);
            }
        }
    }
}
