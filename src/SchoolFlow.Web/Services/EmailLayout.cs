using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SchoolFlow.Web.Data;

namespace SchoolFlow.Web.Services;

/// <summary>One line of the details card in an email ("Request", "From", "Your step" …). Plain text.</summary>
public sealed record EmailRow(string Label, string Value);

/// <summary>A highlighted box in an email: a comment, a reason, a step's instructions. Plain text.</summary>
public sealed record EmailNote(string Label, string Text, string Tone = EmailTones.Brand);

public static class EmailTones
{
    public const string Brand = "brand", Blue = "blue", Amber = "amber", Red = "red", Green = "green", Grey = "grey";
}

/// <summary>
/// What an email says, kept with its notification (as JSON in <see cref="Notification.Email"/>) and drawn by
/// <see cref="EmailLayout"/> when it is sent (queue #35, mock-up <c>docs/mockups/emails.html</c>).
/// Everything here is plain text; the layout encodes it. <c>**words**</c> in <see cref="Intro"/> are shown bold.
/// </summary>
public sealed record EmailCard
{
    /// <summary>The coloured tag above the headline, e.g. "Approval needed".</summary>
    public string Tag { get; init; } = "";
    public string Tone { get; init; } = EmailTones.Grey;
    public string Headline { get; init; } = "";
    public string Intro { get; init; } = "";
    public List<EmailRow> Rows { get; init; } = new();
    public List<EmailNote> Notes { get; init; } = new();
    /// <summary>What the button says ("Review and decide"); the button only shows when there is a link.</summary>
    public string Button { get; init; } = "View request";
    /// <summary>Why the person got it ("You got this because you sent this request.").</summary>
    public string Why { get; init; } = "";
    /// <summary>The short line inbox lists show under the subject.</summary>
    public string Preview { get; init; } = "";
    /// <summary>Set for outside addresses (a parent, a vendor): no button and no email-settings link.</summary>
    public bool External { get; init; }

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string ToJson() => JsonSerializer.Serialize(this, Options);
    public static EmailCard? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<EmailCard>(json, Options); }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// Draws every Greenlight email in one look (queue #35): dark green band with the Greenlight mark and the
/// district name, coloured tag, headline, details card, highlighted notes, a button named for the action with
/// the address printed under it, and a footer saying why the person got it. Tables and inline styles only,
/// so Outlook and Gmail show it the same; no pictures or scripts.
/// </summary>
public static class EmailLayout
{
    private const string Font = "'Segoe UI',Roboto,Helvetica,Arial,sans-serif";
    private static string E(string s) => WebUtility.HtmlEncode(s);

    private static (string Fg, string Bg) Colours(string tone) => tone switch
    {
        EmailTones.Blue => ("#1d5fbf", "#e4eefc"),
        EmailTones.Amber => ("#9a5b00", "#fff1d6"),
        EmailTones.Red => ("#c0283a", "#fde7ea"),
        EmailTones.Green => ("#107a52", "#e2f6ec"),
        EmailTones.Brand => ("#047857", "#e3f3ea"),
        _ => ("#4b5d53", "#eef2ef"),
    };

    /// <summary>Plain text with paragraphs (blank lines) and line breaks, encoded.</summary>
    private static string Paragraphs(string text, string style) =>
        string.Join("", text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => $"<p style=\"{style}\">{E(p.Trim()).Replace("\n", "<br>")}</p>"));

    /// <summary>Encodes the text, then turns **words** into bold.</summary>
    private static string Rich(string text) =>
        Regex.Replace(E(text), @"\*\*(.+?)\*\*", "<b style=\"color:#0f1d16\">$1</b>").Replace("\n", "<br>");

    public static string Tag(string text, string tone)
    {
        var (fg, bg) = Colours(tone);
        // A table cell, not a span: Outlook for Windows ignores padding on inline elements (queue #55).
        return "<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"border-collapse:separate\"><tr>" +
               $"<td bgcolor=\"{bg}\" style=\"background:{bg};color:{fg};font-family:{Font};font-size:11.5px;line-height:14px;font-weight:700;letter-spacing:.06em;text-transform:uppercase;padding:5px 11px;border-radius:999px;mso-line-height-rule:exactly\">{E(text)}</td>" +
               "</tr></table>";
    }

    private static string Details(IReadOnlyList<EmailRow> rows)
    {
        if (rows.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var r in rows)
            sb.Append($"<tr><td width=\"120\" valign=\"top\" style=\"width:120px;padding:6px 12px 6px 0;border:0;color:#4b5d53;font-family:{Font};font-size:13px;line-height:20px;vertical-align:top;mso-line-height-rule:exactly\">{E(r.Label)}</td>" +
                      $"<td valign=\"top\" style=\"padding:6px 0;border:0;color:#0f1d16;font-family:{Font};font-size:14px;line-height:20px;font-weight:600;vertical-align:top;mso-line-height-rule:exactly\">{E(r.Value).Replace("\n", "<br>")}</td></tr>");
        return Space(16) + "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" bgcolor=\"#f6f9f7\" style=\"background:#f6f9f7;border:1px solid #dde6e0;border-radius:10px;border-collapse:separate\">" +
               $"<tr><td style=\"padding:8px 16px\"><table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"border-collapse:collapse\">{sb}</table></td></tr></table>" + Space(16);
    }

    private static string Note(EmailNote n)
    {
        var (fg, _) = Colours(n.Tone);
        return "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\">" +
               // The bar is the text cell's own left border: Outlook drew a separate empty 4px cell in pieces (queue #62).
               $"<tr><td style=\"border-left:4px solid {fg};padding:4px 0 4px 14px;font-family:{Font}\">" +
               (n.Label.Length > 0 ? $"<div style=\"font-size:12px;font-weight:700;color:#4b5d53;text-transform:uppercase;letter-spacing:.05em\">{E(n.Label)}</div>" : "") +
               Paragraphs(n.Text, "font-size:15px;line-height:1.5;color:#0f1d16;margin:2px 0 0") + "</td></tr></table>" + Space(16);
    }

    /// <summary>
    /// A "bulletproof" button (queue #55): Outlook for Windows ignores padding on links, so the padding is on the
    /// table cell, and Outlook gets a rounded VML shape of its own. Other mail apps use the cell.
    /// </summary>
    private static string Button(string text, string url)
    {
        var label = E(text) + " &rarr;";
        var width = Math.Clamp(60 + text.Length * 9, 160, 320);
        return Space(8) +
               "<!--[if mso]>" +
               $"<v:roundrect xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:w=\"urn:schemas-microsoft-com:office:word\" href=\"{E(url)}\" style=\"height:46px;v-text-anchor:middle;width:{width}px\" arcsize=\"20%\" stroke=\"f\" fillcolor=\"#047857\">" +
               $"<w:anchorlock/><center style=\"color:#ffffff;font-family:{Font};font-size:15px;font-weight:bold\">{label}</center></v:roundrect>" +
               "<![endif]--><!--[if !mso]><!-->" +
               "<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"border-collapse:separate\"><tr>" +
               $"<td bgcolor=\"#047857\" style=\"background:#047857;border-radius:10px;padding:13px 24px\">" +
               $"<a href=\"{E(url)}\" style=\"color:#ffffff;font-family:{Font};font-size:15px;line-height:20px;font-weight:700;text-decoration:none;display:block\">{label}</a></td></tr></table>" +
               "<!--<![endif]-->" + Space(10) +
               $"<div style=\"font-family:{Font};font-size:12.5px;line-height:18px;color:#4b5d53;overflow-wrap:anywhere;word-break:break-word\">Or go to <a href=\"{E(url)}\" style=\"color:#065f46;text-decoration:underline\">{E(Plain(url))}</a></div>";
    }

    /// <summary>Vertical space that every mail app keeps (Outlook drops margins on tables).</summary>
    private static string Space(int px) =>
        $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr><td height=\"{px}\" style=\"height:{px}px;font-size:0;line-height:0;mso-line-height-rule:exactly\">&nbsp;</td></tr></table>";


    /// <summary>The address as people would type it: no https://.</summary>
    private static string Plain(string url) => Regex.Replace(url, "^https?://", "", RegexOptions.IgnoreCase);

    /// <param name="link">Absolute link for the button, or null for none.</param>
    /// <param name="baseUrl">The site's address, for the "email settings" link; empty for none.</param>
    /// <param name="district">The district name from Admin → Settings; empty to leave it out.</param>
    /// <param name="forStaff">False for outside addresses (a parent, a vendor), who cannot sign in.</param>
    public static string Render(EmailCard card, string? link, string baseUrl, string district, bool forStaff = true)
    {
        var body = new StringBuilder();
        if (card.Tag.Length > 0) body.Append(Tag(card.Tag, card.Tone)).Append(Space(12));
        body.Append($"<h1 style=\"font-family:{Font};font-size:22px;line-height:28px;color:#0f1d16;margin:0 0 10px;font-weight:800;mso-line-height-rule:exactly\">{E(card.Headline)}</h1>");
        if (card.Intro.Length > 0)
            body.Append(string.Join("", card.Intro.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
                .Select(p => $"<p style=\"font-family:{Font};font-size:15px;line-height:23px;color:#34453b;margin:0 0 8px;mso-line-height-rule:exactly\">{Rich(p.Trim())}</p>")));
        body.Append(Details(card.Rows));
        if (card.Rows.Count == 0 && card.Notes.Count > 0) body.Append(Space(10));
        foreach (var n in card.Notes) body.Append(Note(n));
        if (!string.IsNullOrEmpty(link)) body.Append(Button(card.Button.Length > 0 ? card.Button : "View request", link));
        return Page(card.Preview, body.ToString(), card.Why, baseUrl, district, forStaff);
    }

    /// <summary>
    /// An email with no card: a "Notify" step written by a workflow builder, or one queued before the new look.
    /// The title is the headline and the text keeps its paragraphs.
    /// </summary>
    public static string Generic(string title, string text, string? link, string baseUrl, string district, bool forStaff = true,
        string why = "You got this because a step in a Greenlight request sends it to you.")
    {
        var body = $"<h1 style=\"font-size:22px;line-height:1.3;color:#0f1d16;margin:0 0 12px;font-weight:800\">{E(title)}</h1>" +
                   Paragraphs(text, "font-size:15px;line-height:1.55;color:#34453b;margin:0 0 12px") +
                   (string.IsNullOrEmpty(link) ? "" : Button("View in Greenlight", link));
        var preview = text.Replace("\n", " ").Trim();
        return Page(preview.Length > 140 ? preview[..140] + "…" : preview, body, why, baseUrl, district, forStaff);
    }

    /// <summary>The once-a-day summary: one row per notification, each with its tag and a link.</summary>
    public static string Digest(IReadOnlyList<Notification> items, string baseUrl, string district, DateTime localDay)
    {
        var rows = new StringBuilder();
        foreach (var n in items)
        {
            var card = EmailCard.FromJson(n.Email);
            var link = n.Link.StartsWith('/') && baseUrl.Length > 0 ? baseUrl + n.Link : null;
            var title = link is null ? E(n.Title) : $"<a href=\"{E(link)}\" style=\"color:#065f46;text-decoration:none\">{E(n.Title)}</a>";
            var text = n.Body.Length > 300 ? n.Body[..300] + "…" : n.Body;
            rows.Append("<tr><td style=\"padding:12px 0;border-bottom:1px solid #dde6e0\">" +
                        (card is { Tag.Length: > 0 } ? Tag(card.Tag, card.Tone) : "") +
                        $"<div style=\"font-size:15px;font-weight:700;margin-top:6px\">{title}</div>" +
                        $"<div style=\"color:#4b5d53;font-size:12.5px\">{E(Ui.Local(n.CreatedAt).ToString("ddd MMM d, h:mm tt"))}</div>" +
                        $"<div style=\"font-size:14px;line-height:1.5;color:#34453b;margin-top:2px\">{E(text).Replace("\n", "<br>")}</div></td></tr>");
        }
        var count = $"{items.Count} update{(items.Count == 1 ? "" : "s")}";
        var body = Tag("Daily summary", EmailTones.Grey) + Space(12) +
                   $"<h1 style=\"font-family:{Font};font-size:22px;line-height:28px;color:#0f1d16;margin:0 0 8px;font-weight:800\">Your Greenlight summary for {E(localDay.ToString("dddd"))}</h1>" +
                   $"<p style=\"font-size:15px;line-height:1.55;color:#34453b;margin:0\">{count} since your last summary.</p>" +
                   Space(6) + $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\">{rows}</table>" + Space(10) +
                   (baseUrl.Length > 0 ? Button("Open Greenlight", baseUrl + "/") : "");
        return Page($"{count} from Greenlight.", body,
            "You chose one summary a day. Urgent ones (sent back for changes, escalated, overdue) still come right away.", baseUrl, district, true);
    }

    /// <summary>Alerts to the site's admins (database down / back). Works without the database.</summary>
    public static string Alert(string tag, string tone, string headline, string intro, IReadOnlyList<EmailRow> rows, EmailNote? note, string? link, string buttonText, string district) =>
        Render(new EmailCard
        {
            Tag = tag, Tone = tone, Headline = headline, Intro = intro, Rows = rows.ToList(),
            Notes = note is null ? new() : new() { note }, Button = buttonText, Preview = intro,
            Why = "You got this because your address is set as Greenlight's alert contact (Alerts:DatabaseDownEmail).",
        }, link, "", district, forStaff: true);

    private static string Page(string preview, string inner, string why, string baseUrl, string district, bool forStaff)
    {
        var footer = new StringBuilder();
        if (why.Length > 0) footer.Append(E(why)).Append("<br>");
        footer.Append(district.Length > 0
            ? $"Greenlight is the request system for {E(district)}. It never asks for your password in an email."
            : "Greenlight never asks for your password in an email.");
        if (forStaff && baseUrl.Length > 0)
            footer.Append($"<br><a href=\"{E(baseUrl + "/Notifications")}\" style=\"color:#065f46\">Change your email settings</a> &middot; get them right away or as one summary a day.");
        // Tables with bgcolor and cell padding throughout: Outlook for Windows ignores padding, margins and sizes on
        // divs and spans, and max-width (hence the fixed 600px table it gets instead) (queue #55).
        return "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" bgcolor=\"#eef2ef\" style=\"background:#eef2ef\"><tr><td align=\"center\" style=\"padding:24px 12px\">" +
               $"<div style=\"display:none;max-height:0;overflow:hidden;mso-hide:all\">{E(preview)}</div>" +
               "<!--[if mso]><table role=\"presentation\" width=\"600\" align=\"center\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr><td><![endif]-->" +
               "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" bgcolor=\"#ffffff\" style=\"max-width:600px;margin:0 auto;background:#ffffff;border-radius:14px;border:1px solid #dde6e0;border-collapse:separate\">" +
               "<tr><td bgcolor=\"#0f2e22\" style=\"background:#0f2e22;padding:16px 24px;border-radius:14px 14px 0 0\">" +
               "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr>" +
               "<td valign=\"middle\" bgcolor=\"#0f2e22\" style=\"background:#0f2e22;vertical-align:middle\"><table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"border-collapse:separate\"><tr>" +
               $"<td width=\"30\" height=\"30\" align=\"center\" valign=\"middle\" bgcolor=\"#22c55e\" style=\"width:30px;height:30px;background:#22c55e;border-radius:8px;color:#06281a;font-family:{Font};font-size:17px;line-height:30px;font-weight:800;text-align:center;mso-line-height-rule:exactly\">&#10003;</td>" +
               // The gap is padding on the name's own cell: Outlook drew an empty spacer cell as a white block (queue #62).
               $"<td valign=\"middle\" bgcolor=\"#0f2e22\" style=\"background:#0f2e22;padding-left:10px;color:#ffffff;font-family:{Font};font-size:19px;line-height:30px;font-weight:800;white-space:nowrap;mso-line-height-rule:exactly\">Greenlight</td>" +
               "</tr></table></td>" +
               (district.Length > 0 ? $"<td align=\"right\" valign=\"middle\" bgcolor=\"#0f2e22\" style=\"background:#0f2e22;text-align:right;color:#9fd8b5;font-size:12.5px;vertical-align:middle;font-family:{Font}\">{E(district)}</td>" : "") +
               "</tr></table></td></tr>" +
               $"<tr><td style=\"padding:26px 24px 6px;font-family:{Font}\">{inner}</td></tr>" +
               $"<tr><td style=\"padding:16px 24px 24px;font-family:{Font}\"><table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr><td style=\"border-top:1px solid #dde6e0;padding-top:16px;font-family:{Font};font-size:12.5px;line-height:20px;color:#4b5d53;mso-line-height-rule:exactly\">{footer}</td></tr></table></td></tr>" +
               "</table>" +
               "<!--[if mso]></td></tr></table><![endif]-->" +
               "</td></tr></table>";
    }
}
