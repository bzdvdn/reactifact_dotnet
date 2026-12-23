namespace Reactifact.Knowledge;

/// <summary>Controls whether Confluence child pages are included.</summary>
public enum ConfluenceChildrenMode
{
    /// <summary>Never include child pages.</summary>
    Never,
    /// <summary>Always include child pages.</summary>
    Always,
    /// <summary>Include only when page storage HTML contains a children/pagetree macro.</summary>
    Auto,
}
