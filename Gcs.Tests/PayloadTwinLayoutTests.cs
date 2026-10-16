using Gcs.Core.Geo;

namespace Gcs.Tests;

/// <summary>
/// Container twin topology: how the payload count of the mission profile maps to rings,
/// columns, face angles and heights on the shell. The 3D host renders exactly what this
/// pins, so a container-only profile, the legacy two-payload wire and a six-payload
/// custom profile each get a deterministic, evenly spread layout.
/// </summary>
public sealed class PayloadTwinLayoutTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Nonpositive_Counts_Place_Nothing(int moduleCount)
        => Assert.Empty(PayloadTwinLayout.Place(moduleCount));

    [Fact]
    public void Single_Module_Parks_Mid_Body_Off_The_Ring_Seams()
    {
        PayloadTwinLayout.ModulePlacement placement = Assert.Single(PayloadTwinLayout.Place(1));

        Assert.Equal(0, placement.Row);
        Assert.Equal(1, placement.Columns);
        Assert.Equal(Math.PI, placement.AngleRadians, 6);
        Assert.Equal(0.42, placement.HeightFraction, 6);
    }

    [Theory]
    [InlineData(2, 1, 2)]
    [InlineData(3, 1, 3)]
    [InlineData(4, 1, 4)]
    [InlineData(5, 2, 4)]
    [InlineData(7, 2, 4)]
    [InlineData(8, 2, 4)]
    public void Payloads_Beyond_Four_Stack_Into_A_New_Ring(int count, int expectedRings, int firstRingColumns)
    {
        IReadOnlyList<PayloadTwinLayout.ModulePlacement> placements = PayloadTwinLayout.Place(count);

        Assert.Equal(count, placements.Count);
        Assert.Equal(expectedRings, placements[^1].Row + 1);
        Assert.Equal(firstRingColumns, placements[0].Columns);
    }

    [Fact]
    public void Every_Module_Faces_A_Unique_Angle_Inside_Its_Ring()
    {
        foreach (int count in new[] { 1, 2, 3, 4, 6, 7 })
        {
            IReadOnlyList<PayloadTwinLayout.ModulePlacement> placements = PayloadTwinLayout.Place(count);

            foreach (IGrouping<int, PayloadTwinLayout.ModulePlacement> ring in placements.GroupBy(p => p.Row))
            {
                double[] angles = ring.Select(p => Normalize(p.AngleRadians)).ToArray();

                Assert.Equal(angles.Length, angles.Distinct().Count());
                Assert.All(angles, angle => Assert.InRange(angle, 0.0, 2.0 * Math.PI));
            }
        }
    }

    [Fact]
    public void Placement_Indices_Follow_Profile_Order_And_Rings_Rise_Up_The_Shell()
    {
        IReadOnlyList<PayloadTwinLayout.ModulePlacement> placements = PayloadTwinLayout.Place(6);

        for (int i = 0; i < placements.Count; i++)
        {
            Assert.Equal(i, placements[i].Index);
            Assert.InRange(placements[i].HeightFraction, 0.01, 0.99);
        }

        Assert.True(placements[0].HeightFraction < placements[^1].HeightFraction);
    }

    [Fact]
    public void A_Partial_Last_Ring_Spreads_Over_Its_Own_Column_Count()
    {
        IReadOnlyList<PayloadTwinLayout.ModulePlacement> placements = PayloadTwinLayout.Place(5);

        Assert.Equal(1, placements[4].Columns);
        Assert.Equal(Math.PI, placements[4].AngleRadians, 6);
    }

    private static double Normalize(double radians)
        => ((radians % (2.0 * Math.PI)) + 2.0 * Math.PI) % (2.0 * Math.PI);
}
