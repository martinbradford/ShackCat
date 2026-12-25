namespace ShackCat.Client;

/// <summary>
/// A band that the FTdx101D covers, with the widest edges in any country, and where to start on it
/// before anywhere else is remembered.
/// </summary>
internal sealed record RadioBand(string Name, long LowestHertz, long HighestHertz, ReceiverState Start)
{
    /// <summary>Everything outside the other bands.</summary>
    public static readonly RadioBand General = new("General", 0, long.MaxValue, new ReceiverState(10_000_000, '5'));

    public static readonly RadioBand[] All =
    [
        new("160 m", 1_800_000, 2_000_000, new ReceiverState(1_900_000, '1')),
        new("80 m", 3_500_000, 4_000_000, new ReceiverState(3_700_000, '1')),
        new("60 m", 5_250_000, 5_450_000, new ReceiverState(5_354_000, '2')),
        new("40 m", 7_000_000, 7_300_000, new ReceiverState(7_150_000, '1')),
        new("30 m", 10_100_000, 10_150_000, new ReceiverState(10_115_000, '3')),
        new("20 m", 14_000_000, 14_350_000, new ReceiverState(14_200_000, '2')),
        new("17 m", 18_068_000, 18_168_000, new ReceiverState(18_130_000, '2')),
        new("15 m", 21_000_000, 21_450_000, new ReceiverState(21_250_000, '2')),
        new("12 m", 24_890_000, 24_990_000, new ReceiverState(24_950_000, '2')),
        new("10 m", 28_000_000, 29_700_000, new ReceiverState(28_500_000, '2')),
        new("6 m", 50_000_000, 54_000_000, new ReceiverState(50_150_000, '2')),
        new("4 m", 70_000_000, 70_500_000, new ReceiverState(70_200_000, '2')),
        new("MW", 500_000, 1_799_999, new ReceiverState(999_000, '5')),
        General,
    ];

    public static RadioBand Of(long hertz)
    {
        return All.First(band => hertz >= band.LowestHertz && hertz <= band.HighestHertz);
    }

    public override string ToString()
    {
        return Name;
    }
}

/// <summary>A mode of the FTdx101D, with its code in the CAT command MD and the radio's own name for it.</summary>
internal sealed record RadioMode(string Name, char Code)
{
    public static readonly RadioMode[] All =
    [
        new("LSB", '1'),
        new("USB", '2'),
        new("CW-L", '7'),
        new("CW-U", '3'),
        new("AM", '5'),
        new("AM-N", 'D'),
        new("FM", '4'),
        new("FM-N", 'B'),
        new("DATA-L", '8'),
        new("DATA-U", 'C'),
        new("DATA-FM", 'A'),
        new("DATA-FM-N", 'F'),
        new("RTTY-L", '6'),
        new("RTTY-U", '9'),
        new("PSK", 'E'),
    ];

    /// <summary>The mode with this code, or null if there is none.</summary>
    public static RadioMode? Of(char code)
    {
        return Array.Find(All, mode => mode.Code == code);
    }

    public override string ToString()
    {
        return Name;
    }
}
