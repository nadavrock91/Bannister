using System.Text;
using Bannister.Models;

namespace Bannister.Services;

public enum ConsultJarvisPromptKind { Discussion, Direct, Extraction }

/// <summary>One prompt contract for discussion, transcript extraction and direct answers.</summary>
public static class ConsultJarvisPromptBuilder
{
    public static string Discussion(string topic, string context, IReadOnlyList<CompanionDataPoint> points,
        IReadOnlyList<FocusBulletPoint> focus, bool includeEvidence, bool includeFocus, string? recommendationSchema = null, string? callerInstructions = null, string? responseFormat = null)
    {
        var text = new StringBuilder();
        text.AppendLine("DISCUSSION INSTRUCTIONS:");
        text.AppendLine($"Discuss this topic with me: {topic}\nPage context:\n{context}");
        text.AppendLine("Ask me useful questions one at a time, then discuss alternatives, constraints and tradeoffs with me. Do not assume facts without evidence. Do not repeat facts already stated above.");
        if (!string.IsNullOrWhiteSpace(callerInstructions)) text.AppendLine(callerInstructions);
        AppendEvidence(text, points, focus, includeEvidence, includeFocus);
        text.AppendLine("The later extraction step will use the following output contract. Discuss first; do not return the final extraction until asked.");
        bool extractPoints = responseFormat == null && (recommendationSchema == null || includeEvidence || includeFocus);
        if (extractPoints) CompanionService.AppendExtractionFormat(text);
        AppendOutputContract(text, recommendationSchema, extractPoints, deferred: true, responseFormat: responseFormat);
        text.AppendLine("For your first reply, ask your first useful question and begin the discussion. Do not return the final extraction blocks yet.");
        return text.ToString();
    }

    public static string Final(string topic, string context, string conversation, Companion persona,
        IReadOnlyList<CompanionDataPoint> points, IReadOnlyList<FocusBulletPoint> focus, IReadOnlyList<Game> games,
        string? recommendationSchema, bool includeEvidence, bool includeFocus, bool direct, string? directInstructions = null, string? responseFormat = null)
    {
        var text = new StringBuilder();
        text.AppendLine(direct ? "DIRECT INSTRUCTIONS:" : "EXTRACTION INSTRUCTIONS:");
        if (!direct) {
            if (string.IsNullOrWhiteSpace(conversation)) throw new ArgumentException("Paste the complete conversation into Step 2 before copying the extraction prompt.", nameof(conversation));
            text.AppendLine("Extract the final answer from the page context and pasted conversation below. Return the requested data-point changes and/or page recommendation using the exact output contract and BEGIN/END markers. Do not comment on the conversation or ideas, continue the discussion, or ask questions.");
        }
        text.AppendLine($"Task: {topic}\nPage context:\n{context}");
        if (direct) {
            text.AppendLine(responseFormat == null
                ? "Skip the discussion and immediately return the final answer. Do not ask questions or wait for a conversation. Make reasonable assumptions where needed and list them briefly in the assumptions field. Do not repeat facts already stated above."
                : "Skip the discussion and immediately return the final import. Do not ask questions. Use only the page import format specified below; no commentary or JSON wrapper.");
        }
        else if (!string.IsNullOrWhiteSpace(conversation)) {
            text.AppendLine("CONVERSATION:"); text.AppendLine(conversation);
        }
        // Caller rules (for example placement defaults and overflow) apply to both routes.
        if (!string.IsNullOrWhiteSpace(directInstructions)) text.AppendLine(directInstructions);
        bool extractPoints = responseFormat == null && (recommendationSchema == null || includeEvidence || includeFocus);
        if (extractPoints) {
            text.AppendLine(CompanionService.BuildExtractionPrompt(persona, new CompanionInterview(),
                includeEvidence ? points : [], games, direct: direct, includeTranscript: false));
            text.AppendLine("Never turn assumptions, proposed plans or hypothetical outcomes into personal facts or accomplishments. Only extract facts explicitly supported by the supplied context or conversation.");
        }
        if (includeFocus && focus.Count > 0) AppendFocus(text, focus);
        if ((includeEvidence && points.Count > 0) || (includeFocus && focus.Count > 0)) AppendPrivacyNote(text);
        AppendOutputContract(text, recommendationSchema, extractPoints, responseFormat: responseFormat);
        return text.ToString();
    }

    private static void AppendOutputContract(StringBuilder text, string? recommendationSchema, bool extractPoints, bool deferred = false, string? responseFormat = null)
    {
        if (responseFormat != null) {
            text.AppendLine("Page import format (use this exact format, without a JSON recommendation wrapper):");
            text.AppendLine(responseFormat); return;
        }
        if (extractPoints) {
            text.AppendLine("Put only applicable data-point assignment lines inside this block, each marker on its own line. Leave the block empty if there are no supported new changes:");
            text.AppendLine("BEGIN DATA POINTS\n<applicable data-point assignment lines in the format above>\nEND DATA POINTS");
        }
        if (recommendationSchema != null) {
            text.AppendLine("Page recommendation requirements and example:"); text.AppendLine(recommendationSchema);
            text.AppendLine("Include a short assumptions field at the root of the recommendation JSON object: an array of short strings, or [] when no assumptions were needed.");
            text.AppendLine("Return the recommendation in exactly this section, replacing the placeholder with one valid JSON object:");
            text.AppendLine("BEGIN RECOMMENDATION\n<JSON object matching the requirements above>\nEND RECOMMENDATION");
            text.AppendLine("For the final extraction, use double quotes, JSON arrays and numbers; no comments or trailing commas. Do not put explanations or data-point changes in the JSON block.");
            if (!deferred) text.AppendLine("Do not add discussion outside the requested output sections.");
        }
        else {
            text.AppendLine("After the data-point block, include exactly this assumptions section, using a short array of strings or an empty array:");
            text.AppendLine("BEGIN ASSUMPTIONS\n{\"assumptions\":[]}\nEND ASSUMPTIONS");
        }
    }

    public static void EnsureComplete(string prompt, ConsultJarvisPromptKind kind, string? recommendationSchema, bool dataPoints, string? responseFormat = null)
    {
        if (responseFormat != null) {
            if (string.IsNullOrWhiteSpace(responseFormat) || !prompt.StartsWith(kind.ToString().ToUpperInvariant() + " INSTRUCTIONS:", StringComparison.Ordinal) ||
                !prompt.Contains("Page context:", StringComparison.Ordinal) || !prompt.Contains("Page import format", StringComparison.Ordinal) || !prompt.Contains(responseFormat, StringComparison.Ordinal))
                throw new InvalidOperationException("The generated import prompt is incomplete. Nothing was copied.");
            return;
        }
        bool recommendation = recommendationSchema != null;
        string header = kind.ToString().ToUpperInvariant() + " INSTRUCTIONS:";
        bool Block(string name) => prompt.Contains("BEGIN " + name, StringComparison.Ordinal) && prompt.Contains("END " + name, StringComparison.Ordinal);
        if (!prompt.StartsWith(header, StringComparison.Ordinal) || !prompt.Contains("Page context:", StringComparison.Ordinal) ||
            (recommendation && (string.IsNullOrWhiteSpace(recommendationSchema) || !prompt.Contains(recommendationSchema, StringComparison.Ordinal) ||
                !Block("RECOMMENDATION") || !prompt.Contains("Page recommendation requirements and example:", StringComparison.Ordinal))) ||
            (dataPoints && (!Block("DATA POINTS") || !prompt.Contains("addPoint[1]", StringComparison.Ordinal))) ||
            (!recommendation && !Block("ASSUMPTIONS")))
            throw new InvalidOperationException("The generated Consult Jarvis prompt is incomplete. Nothing was copied. Reopen Consult Jarvis and retry.");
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
