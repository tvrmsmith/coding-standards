namespace Consumer;

/// <summary>
/// S3776 at its threshold of 15: <see cref="AtTheLimit"/> scores exactly 15 and must stay silent,
/// <see cref="OverTheLimit"/> scores 16 and must report. <see cref="EmptyBody"/> trips S1186, a
/// Sonar rule on by default, so its absence is what shows every other Sonar rule was muted.
/// </summary>
public static class CognitiveComplexity
{
    /// <summary>Fifteen flat <c>if</c> statements, one point each.</summary>
    public static int AtTheLimit(int a)
    {
        var r = 0;
        if (a == 1) r++;
        if (a == 2) r++;
        if (a == 3) r++;
        if (a == 4) r++;
        if (a == 5) r++;
        if (a == 6) r++;
        if (a == 7) r++;
        if (a == 8) r++;
        if (a == 9) r++;
        if (a == 10) r++;
        if (a == 11) r++;
        if (a == 12) r++;
        if (a == 13) r++;
        if (a == 14) r++;
        if (a == 15) r++;
        return r;
    }

    /// <summary>Sixteen flat <c>if</c> statements, one point each.</summary>
    public static int OverTheLimit(int a)
    {
        var r = 0;
        if (a == 1) r++;
        if (a == 2) r++;
        if (a == 3) r++;
        if (a == 4) r++;
        if (a == 5) r++;
        if (a == 6) r++;
        if (a == 7) r++;
        if (a == 8) r++;
        if (a == 9) r++;
        if (a == 10) r++;
        if (a == 11) r++;
        if (a == 12) r++;
        if (a == 13) r++;
        if (a == 14) r++;
        if (a == 15) r++;
        if (a == 16) r++;
        return r;
    }

    /// <summary>Empty on purpose.</summary>
    public static void EmptyBody()
    {
    }
}
