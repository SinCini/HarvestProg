namespace HarvestProg.Enums;

/// <summary>The three garden patch (bed) sizes, named by how many crops they hold.</summary>
public enum GardenPatchSize : byte
{
    FourPlot,
    SixPlot,
    EightPlot,
}

public static class GardenPatchSizeExtensions
{
    // Grid layouts, row by row. Each number is a plot index (0-based); -1 is an empty cell.
    // These are static so they aren't re-allocated every frame while the window draws.
    private static readonly int[,] FourPlotLayout =
    {
        { 0, 1 },
        { 2, 3 },
    };

    private static readonly int[,] SixPlotLayout =
    {
        { 0, 1, 2 },
        { 3, 4, 5 },
    };

    // 3x3 with the centre left empty. The game numbers the beds clockwise from the top left:
    //   1 2 3
    //   8   4
    //   7 6 5
    private static readonly int[,] EightPlotLayout =
    {
        { 0, 1, 2 },
        { 7, -1, 3 },
        { 6, 5, 4 },
    };

    public static int PlotCount(this GardenPatchSize size)
        => size switch
        {
            GardenPatchSize.FourPlot  => 4,
            GardenPatchSize.SixPlot   => 6,
            GardenPatchSize.EightPlot => 8,
            _                         => 0,
        };

    public static string Label(this GardenPatchSize size)
        => size switch
        {
            GardenPatchSize.FourPlot  => "4-plot bed (2x2)",
            GardenPatchSize.SixPlot   => "6-plot bed (2x3)",
            GardenPatchSize.EightPlot => "8-plot bed (3x3)",
            _                         => "Unknown",
        };

    public static int[,] Layout(this GardenPatchSize size)
        => size switch
        {
            GardenPatchSize.FourPlot => FourPlotLayout,
            GardenPatchSize.SixPlot  => SixPlotLayout,
            _                        => EightPlotLayout,
        };
}
