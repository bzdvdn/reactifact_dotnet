namespace Reactifact;

/// <summary>Optional durable reviewer annotation surface implemented by trace stores.</summary>
public interface ITraceReviewStore
{
    /// <summary>Lists tag vocabulary entries with run counts.</summary>
    IReadOnlyList<TraceTag> ListTags();

    /// <summary>Tags runs with note/color; returns the number of matched runs.</summary>
    int TagRuns(IReadOnlyList<string> runIds, string tag, string note = "", string color = "");

    /// <summary>Removes a tag from runs; returns the number of removed assignments.</summary>
    int UntagRuns(IReadOnlyList<string> runIds, string tag);

    /// <summary>Sets or updates a tag vocabulary color.</summary>
    void SetTagColor(string name, string color);

    /// <summary>Renames a tag across vocabulary and assignments.</summary>
    void RenameTag(string oldName, string newName, string? color = null);

    /// <summary>Deletes a tag from vocabulary and every run.</summary>
    void DeleteTag(string name);

    /// <summary>Lists annotations for a trace.</summary>
    IReadOnlyList<TraceTagAssignment> Annotations(string traceId);
}
