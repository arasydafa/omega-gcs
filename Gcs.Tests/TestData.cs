namespace Gcs.Tests;

/// <summary>
/// Reference frames. The first two lines are byte-for-byte copies of
/// Data_Dummy_GUI_Bamantara.ino from the read-only base repo (loop() emits one line
/// per second, terminated with "\n\r").
/// </summary>
internal static class TestData
{
    /// <summary>Data_Dummy_GUI_Bamantara.ino line 8.</summary>
    public const string InoLine8 =
        "2722,15:00:10,0100,C,F,N,N,380,29.5,1.06,03:00:10,-7.2802,112.7831,62.8,6," +
        "SP2Release,0045,0020,SP2XON,2722,15:00:10,45,SP1,435,29.7,37," +
        "2722,15:00:10,20,SP2,400,30,35";

    /// <summary>Data_Dummy_GUI_Bamantara.ino line 10 — the only sample whose SP counts
    /// are 4 digits everywhere, so it clears the legacy length gate.</summary>
    public const string InoLine10 =
        "2722,15:00:11,0101,C,F,N,N,375,29.5,1.06,03:00:11,-7.2802,112.7831,62.8,6," +
        "SP2Release,0046,0021,SP2XON,2722,15:00:11,0046,SP1,432,29.7,37," +
        "2722,15:00:11,0021,SP2,397,30,35";

    public const string DefaultInoFilePath =
        @"D:\Code\Team\GUI-Bamantara-EEPISAT-G02\Data_Dummy_GUI_Bamantara.ino";

    /// <summary>Rewrites a single field of a comma-separated frame.</summary>
    public static string WithField(string line, int index, string value)
    {
        string[] parts = line.Split(',');
        parts[index] = value;
        return string.Join(",", parts);
    }

    /// <summary>Swaps the field separator while leaving timestamps such as 15:00:10 alone.</summary>
    public static string WithDelimiter(string line, char delimiter)
        => line.Replace(',', delimiter);

    public static string WithEnvelope(string line, string header, string footer)
        => header + line + footer;
}
