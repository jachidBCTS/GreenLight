using SchoolFlow.Core.Expressions;

namespace SchoolFlow.Core.Forms;

/// <summary>Queue #122: the automatic request title from the form's <see cref="FormDefinition.TitlePattern"/>.</summary>
public static class RequestTitle
{
    /// <summary>
    /// The pattern worked out with the answers (and submitter, run, today…), or null when the form has no pattern.
    /// A placeholder that fails gives an empty title, so the request shows the form's name instead.
    /// </summary>
    public static string? From(FormDefinition form, IDictionary<string, object?> context)
    {
        if (string.IsNullOrWhiteSpace(form.TitlePattern)) return null;
        try { return Template.Render(form.TitlePattern, new Scope(context)); }
        catch (ExpressionException) { return ""; }
    }
}
