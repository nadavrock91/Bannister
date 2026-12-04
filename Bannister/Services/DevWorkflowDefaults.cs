using Bannister.Models;

namespace Bannister.Services;

public static class DevWorkflowDefaults
{
    public static IReadOnlyList<DevWorkflowSeedDefinition> Seeds { get; } =
    [
        new DevWorkflowSeedDefinition(
            "website-builder-flow-v1",
            "Website builder flow",
            [new DevWorkflowVariableSeed("site_url", "The website address to test")],
            [
                new DevWorkflowStep
                {
                    SortOrder = 0,
                    StepType = "Check",
                    Title = "Check git is up to date",
                    CheckKind = "GitUpToDate",
                    Text = "Check git is up to date"
                },
                new DevWorkflowStep
                {
                    SortOrder = 1,
                    StepType = "Copy",
                    Title = "Copy QA template",
                    Text = WebsiteQaTemplate
                }
            ])
    ];

    private const string WebsiteQaTemplate = """
SITE TO TEST: {var.site_url}

I need a QA report of the current state of the website.

Test the site thoroughly. Report findings in a specific C# format that my Bannister tool parses.

=== REPORT FORMAT ===

Output ONLY a single C# code block. No preamble, no closing remarks, no commentary outside the code block.

```csharp
qaReport.CapturedAt = "<ISO 8601 UTC timestamp>";

qaReport.Working[1] = "One-line summary of what works.";
qaReport.Working[2] = "Next working item.";

qaReport.Broken[1].Title = "One-line summary of what's broken";
qaReport.Broken[1].Steps = "Step 1 | Step 2 | Step 3";
qaReport.Broken[1].Detail = "Impact and context.";
qaReport.Broken[1].Url = "https://the-url-where-issue-lives.com";

qaReport.Broken[2].Title = "...";

qaReport.Rough[1].Title = "...";
qaReport.Rough[1].Detail = "...";
qaReport.Rough[1].Url = "...";

qaReport.Missing[1].Title = "No user accounts";
qaReport.Missing[2].Title = "No personal watchlists";
```

=== RULES ===

- Sections: Working, Broken, Rough, Missing.
- Working items: single string per index — just a Title-like sentence.
- Broken items: Title (required), Steps (required, pipe-separated with " | "), Detail (required), Url (required).
- Rough items: Title (required), Detail (required), Url (required). Steps optional.
- Missing items: Title (required). Steps/Detail/Url optional.
- Number items sequentially per section starting at 1.
- Escape any double quotes inside strings with \\".
- No line breaks inside strings — one line per assignment.
- Steps use " | " (space-pipe-space) as separator.
- No trailing commas, no comments inside the code block.
- Include ALL findings. Do not summarize or omit.

Output ONLY the C# code block.

{project.constraints}
""";
}
