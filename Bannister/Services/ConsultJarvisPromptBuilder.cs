using System.Text;
using Bannister.Models;

namespace Bannister.Services;

/// <summary>One prompt contract for discussion, transcript extraction and direct answers.</summary>
public static class ConsultJarvisPromptBuilder
{
    public static string Discussion(string topic, string context, IReadOnlyList<CompanionDataPoint> points,
        IReadOnlyList<FocusBulletPoint> focus, bool includeEvidence, bool includeFocus)
    {
        var text = new StringBuilder();
        text.AppendLine($"Discuss this topic with me: {topic}\n{context}");
        text.AppendLine("Ask me useful questions one at a time, then discuss alternatives, constraints and tradeoffs with me. Do not assume facts without evidence. Do not repeat facts already stated above.");
        AppendEvidence(text, points, focus, includeEvidence, includeFocus);
        return text.ToString();
    }

    public static string Final(string topic, string context, string conversation, Companion persona,
        IReadOnlyList<CompanionDataPoint> points, IReadOnlyList<FocusBulletPoint> focus, IReadOnlyList<Game> games,
        string? recommendationSchema, bool includeEvidence, bool includeFocus, bool direct, string? directInstructions = null)
    {
        var text = new StringBuilder();
        text.AppendLine($"Task: {topic}\nPage context:\n{context}");
        if (direct) {
            text.AppendLine("Skip the discussion and immediately return the final answer. Do not ask questions or wait for a conversation. Make reasonable assumptions where needed and list them briefly in the assumptions field. Do not repeat facts already stated above.");
            if (!string.IsNullOrWhiteSpace(directInstructions)) text.AppendLine(directInstructions);
        }
        else if (!string.IsNullOrWhiteSpace(conversation)) {
            text.AppendLine("CONVERSATION:"); text.AppendLine(conversation);
        }
        bool extractPoints = recommendationSchema == null || includeEvidence || includeFocus;
        if (extractPoints) {
            text.AppendLine(CompanionService.BuildExtractionPrompt(persona, new CompanionInterview(),
                includeEvidence ? points : [], games, direct: direct, includeTranscript: false));
            text.AppendLine("Never turn assumptions, proposed plans or hypothetical outcomes into personal facts or accomplishments. Only extract facts explicitly supported by the supplied context or conversation.");
            if (direct) text.AppendLine("Put only applicable data-point assignment lines inside BEGIN DATA POINTS / END DATA POINTS, with each marker on its own line. If there are no supported new changes, leave that block empty.");
        }
        if (includeFocus && focus.Count > 0) AppendFocus(text, focus);
        if ((includeEvidence && points.Count > 0) || (includeFocus && focus.Count > 0)) AppendPrivacyNote(text);
        if (recommendationSchema != null) {
            text.AppendLine("Page recommendation requirements and example:"); text.AppendLine(recommendationSchema);
            if (direct) text.AppendLine("Include a short assumptions field at the root of the recommendation JSON object: an array of short strings, or [] when no assumptions were needed.");
            text.AppendLine("Return the recommendation in exactly this section, replacing the placeholder with one valid JSON object:");
            text.AppendLine("BEGIN RECOMMENDATION\n<JSON object matching the requirements above>\nEND RECOMMENDATION");
            text.AppendLine("Use double quotes, JSON arrays and numbers; no comments or trailing commas. Do not put explanations or data-point changes in the JSON block. Do not add discussion outside the requested output sections.");
        }
        else if (direct) {
            text.AppendLine("After the data-point block, include exactly this assumptions section, using a short array of strings or an empty array:");
            text.AppendLine("BEGIN ASSUMPTIONS\n{\"assumptions\":[]}\nEND ASSUMPTIONS");
        }
        return text.ToString();
    }

    private static void AppendEvidence(StringBuilder text, IReadOnlyList<CompanionDataPoint> points,
        IReadOnlyList<FocusBulletPoint> focus, bool includeEvidence, bool includeFocus)
    {
        if (includeEvidence && points.Count > 0) {
            text.AppendLine("Existing Context Game data points:");
            foreach (var point in points) text.AppendLine($"DP{point.Id} [priority {point.Priority}]: {point.Text}");
        }
        if (includeFocus && focus.Count > 0) AppendFocus(text, focus);
        if ((includeEvidence && points.Count > 0) || (includeFocus && focus.Count > 0)) AppendPrivacyNote(text);
    }
    private static void AppendFocus(StringBuilder text, IReadOnlyList<FocusBulletPoint> focus)
    {
        text.AppendLine("Focus Context, current ordered strategy (context only; do not change it in this flow):");
        foreach (var point in focus) text.AppendLine($"FC{point.Id}: {point.Text}");
    }
    private static void AppendPrivacyNote(StringBuilder text) =>
        text.AppendLine("References such as [PRIVATE_REF:123] identify private activities; never infer or supply their names.");
}
