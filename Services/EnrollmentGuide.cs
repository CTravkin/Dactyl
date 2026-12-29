namespace BioKeyReset.Services;

// WinBio specifies sample counts, not an acquisition order. Suggest a way to
// cover the requested areas without claiming which area was actually captured.
internal readonly record struct EnrollmentGuide(int Total, int Center, int Top, int Bottom, int Left, int Right)
{
    public static EnrollmentGuide Create(int total, int center = 0, int top = 0, int bottom = 0,
        int left = 0, int right = 0)
    {
        // Reject bogus estimates from drivers, including ULONG_MAX.
        if (total is <= 0 or > 1000) return default;
        if (center < 0 || top < 0 || bottom < 0 || left < 0 || right < 0 ||
            (long)center + top + bottom + left + right != total)
            return new(total, 0, 0, 0, 0, 0);
        return new(total, center, top, bottom, left, right);
    }

    public int? Expected(int accepted) => accepted < Total ? Total : null;

    public string Hint(int accepted)
    {
        if (accepted < Center) return accepted == 0 ? "TouchCenter" : "LiftCenter";
        if (accepted < Center + Top) return "TouchTip";
        if (accepted < Center + Top + Bottom) return "TouchBase";
        if (accepted < Center + Top + Bottom + Left) return "TouchLeft";
        if (accepted < Center + Top + Bottom + Left + Right) return "TouchRight";
        return accepted == 0 ? "Touch" : "LiftFinger";
    }
}
