namespace ZOpenStorm.Core;

/// <summary>N515C-1007 working colour, before per-LED effects and display rendering.</summary>
public readonly record struct N515cRgb(byte Red, byte Green, byte Blue)
{
    // 0x5F84. This cycle is independent of the seven B13 preset indices.
    public static IReadOnlyList<N515cRgb> Palette { get; } = Array.AsReadOnly<N515cRgb>([
        new(255, 0, 0), new(255, 50, 0), new(255, 180, 0), new(0, 255, 0),
        new(0, 255, 255), new(0, 0, 255), new(255, 0, 100)
    ]);

    public N515cRgb WithBrightness(byte percent)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, (byte)100);
        return ScaleLightness(percent, 100);
    }

    // 0x2444 converts the already brightness-adjusted work RGB a second time.
    public N515cRgb Shine(byte level)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(level, (byte)100);
        return ScaleLightness(level * level, 10000);
    }

    // Integer HSL240. Conversion rounds once per component, scaling truncates.
    // Even 100% passes through both conversions (0x2F7C and 0x0FEC).
    private N515cRgb ScaleLightness(int numerator, int denominator)
    {
        int max = Math.Max(Red, Math.Max(Green, Blue));
        int min = Math.Min(Red, Math.Min(Green, Blue));
        int delta = max - min, sum = max + min;
        int original = Round(120 * sum, 255);
        int lightness = original * numerator / denominator;
        if (delta == 0)
        {
            byte grey = (byte)(lightness * 255 / 240);
            return new(grey, grey, grey);
        }

        int saturation = Round(delta * 240, original <= 120 ? sum : 510 - sum);
        int Distance(int channel) => Round((max - channel) * 40, delta);
        // In this image 0x30F6–0x3104 adds 160 to r7 then subtracts r7
        // again for a strict blue maximum. Red and green win ties.
        int hue = Red == max ? (Distance(Blue) - Distance(Green) + 240) % 240 :
            Green == max ? 80 + Distance(Red) - Distance(Blue) : 160;
        int high = lightness <= 120
            ? Round(lightness * (240 + saturation), 240)
            : lightness + saturation - Round(lightness * saturation, 240);
        int low = 2 * lightness - high;

        byte Channel(int phase)
        {
            // 0x10F6 treats a negative phase as unsigned, landing on the low plateau.
            if (phase > 240) phase -= 240;
            int value = phase switch
            {
                < 0 or >= 160 => low,
                < 40 => low + Round((high - low) * phase, 40),
                < 120 => high,
                _ => low + Round((high - low) * (160 - phase), 40)
            };
            return (byte)Round(value * 255, 240);
        }

        return new(Channel(hue + 80), Channel(hue), Channel(hue - 80));
    }

    private static int Round(int value, int divisor) => (value + divisor / 2) / divisor;
}
