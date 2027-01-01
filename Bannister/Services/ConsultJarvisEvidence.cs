using System.Text;

namespace Bannister.Services;

/// <summary>A compact caller-owned evidence section, with stable references in Text for citations.</summary>
public sealed record ConsultJarvisEvidenceSection(string Key, string Label, string Text, int ItemCount = 0, int OmittedCount = 0);

public sealed record ConsultJarvisLinkedEvidence(IReadOnlyList<ConsultJarvisEvidenceSection> Sections,
    int HiddenItems = 0, string? PrivacyNotice = null)
{
    public string AppendTo(string context, string? inputTitle, string input)
    {
        var text = new StringBuilder(context);
        if (inputTitle != null) text.AppendLine($"\n{inputTitle}:\n{input}");
        if (Sections.Count > 0) text.AppendLine("\nLINKED PAGE DATA (cite the references when relying on this evidence):");
        foreach (var section in Sections) {
            text.AppendLine($"\n{section.Label} [{section.Key}]:");
            text.AppendLine(section.Text);
            if (section.OmittedCount > 0) text.AppendLine($"{section.OmittedCount} older items omitted from this section.");
        }
        return text.ToString();
    }
}
