using System;
using System.Collections.Generic;
using System.Linq;
using BlockBuilder.Core;
using Xunit;

namespace BlockBuilder.Core.Tests
{
    public class GapFillTests
    {
        private static List<Vec2> Rect(double x0, double y0, double x1, double y1) =>
            new List<Vec2> { new Vec2(x0, y0), new Vec2(x1, y0), new Vec2(x1, y1), new Vec2(x0, y1) };

        private static PaletteItem Item(string id, int cellsW, int cellsD, double weight = 1, bool road = true) =>
            new PaletteItem { Id = id, Width = cellsW * 8, Depth = cellsD * 8, Weight = weight, RequiresRoad = road };

        private static readonly PaletteItem[] kSizes = { Item("1x1", 1, 1), Item("2x2", 2, 2), Item("3x3", 3, 3) };

        /// <summary>A straight road with its curb at y = 0 and lots on x 0..16 and 32..48: a 16 m gap.</summary>
        private static GapSite Gap(double x, double y)
        {
            var site = new GapSite { At = new Vec2(x, y) };
            site.Areas.Add(Rect(0, 0, 100, 40));
            site.Roads.Add(new RoadSegment { A = new Vec2(-20, -4), B = new Vec2(120, -4), Width = 8 });
            site.Blocked.Add(new Obb(new Vec2(8, 8), new Vec2(0, -1), 16, 16));
            site.Blocked.Add(new Obb(new Vec2(40, 8), new Vec2(0, -1), 16, 16));
            return site;
        }

        [Theory]
        [InlineData(16.3, 1)]
        [InlineData(21.7, 5)]
        [InlineData(31.6, 14)]
        public void FillsAGapExactly_WhereverItIsClicked(double x, double y)
        {
            Assert.True(GapFill.TryPick(Gap(x, y), kSizes, new Random(1), out var lot));

            Assert.Equal("2x2", lot.ItemId);
            Assert.InRange(lot.Box.Center.X, 23.98, 24.02);
            Assert.InRange(lot.Box.Center.Y, 7.98, 8.02);
            Assert.True(lot.Box.Forward.Y < -0.99, "the lot should face the road");
        }

        [Fact]
        public void PicksAmongTheLargestSizeAtRandom()
        {
            var items = new[] { Item("small", 1, 1, 50), Item("a", 2, 2), Item("b", 2, 2), Item("off", 2, 2, 0) };
            var rng = new Random(7);
            var seen = new HashSet<string>();
            for (int i = 0; i < 60; i++)
            {
                Assert.True(GapFill.TryPick(Gap(24, 5), items, rng, out var lot));
                seen.Add(lot.ItemId);
            }

            Assert.Equal(new[] { "a", "b" }, seen.OrderBy(s => s));
        }

        [Theory]
        [InlineData(24, -4)]   // on the road
        [InlineData(8, 5)]     // on a lot
        [InlineData(120, 5)]   // outside the area
        public void NothingWhereThereIsNoFreeGround(double x, double y)
        {
            Assert.False(GapFill.TryPick(Gap(x, y), kSizes, new Random(1), out _));
        }

        [Fact]
        public void ARoadBuildingStaysOnTheCurb_AParkMaySitInside()
        {
            var site = Gap(60, 30);
            Assert.False(GapFill.TryPick(site, new[] { Item("house", 1, 1) }, new Random(1), out _));
            Assert.True(GapFill.TryPick(site, new[] { Item("park", 1, 1, 1, false) }, new Random(1), out var lot));
            Assert.True(Polygon.PointInObb(lot.Box, site.At));
        }

        /// <summary>Every lot of a fill can be taken out and put back, also on a curve and with overlaps.</summary>
        [Theory]
        [InlineData(0, 0)]
        [InlineData(4, 2)]
        public void ARemovedLotCanBeFilledAgain(double side, double back)
        {
            var roads = new List<RoadSegment>();
            var points = Enumerable.Range(0, 25).Select(i => new Vec2(i * 10, 30 * Math.Sin(i * Math.PI / 24))).ToList();
            for (int i = 0; i + 1 < points.Count; i++)
            {
                roads.Add(new RoadSegment { A = points[i], B = points[i + 1], Width = 8, Id = i });
            }

            var request = new LayoutRequest
            {
                Boundary = Rect(0, -60, 240, 100),
                ExistingRoads = roads,
                Options = { OverlapSide = side, OverlapBack = back, SnapBoundaryToCurbs = false },
            };
            request.Items.AddRange(new[] { Item("1x2", 1, 2), Item("2x2", 2, 2), Item("3x3", 3, 3) });
            var fill = LayoutEngine.Run(request);
            Assert.True(fill.Placements.Count > 5);

            foreach (var removed in fill.Placements)
            {
                var others = fill.Placements.Where(p => p != removed).Select(p => p.Box).ToList();
                // A point of the removed lot that no neighbour overlaps.
                var at = removed.Box.Center + removed.Box.Forward * (removed.Box.Depth / 2 - 1);
                if (others.Any(o => Polygon.PointInObb(o, at)))
                {
                    continue;
                }

                var site = new GapSite { At = at, OverlapSide = side, OverlapBack = back, Roads = roads, Blocked = others };
                site.Areas.Add(request.Boundary);
                site.Vacated.Add(removed.Box);

                Assert.True(GapFill.TryPick(site, request.Items, new Random(1), out var lot), $"nothing fits where {removed.ItemId} was at {removed.Box.Center}");
                Assert.True(lot.Box.Width * lot.Box.Depth >= removed.Box.Width * removed.Box.Depth - 0.5);
            }
        }
    }
}
