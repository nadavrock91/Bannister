using System.Globalization;
using System.Text;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public class PromptComparisonsPage : ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly PromptComparisonService _service;
    private readonly VerticalStackLayout _content = new() { Padding = 16, Spacing = 12 };
    private readonly Picker _groupPicker;
    private List<PromptComparisonGroup> _groups = [];
    private PromptComparisonGroup? _group;
    private string _tab = "Targets";
    private bool _loading;
    private int _compareTargetId;
    private int _libraryTargetId;

    public PromptComparisonsPage(AuthService auth, PromptComparisonService service)
    {
        _auth = auth;
        _service = service;
        Title = "Prompt Comparisons";
        _groupPicker = MakePicker("Choose a comparison group");
        _groupPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (_loading) return;
            _group = _groupPicker.SelectedIndex >= 0 && _groupPicker.SelectedIndex < _groups.Count
                ? _groups[_groupPicker.SelectedIndex]
                : null;
            _compareTargetId = 0;
            _libraryTargetId = 0;
            await RenderAsync();
        };
        Content = new ScrollView { Content = _content };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadGroupsAsync();
    }

    private async Task LoadGroupsAsync(int selectId = 0)
    {
        _loading = true;
        try
        {
            var currentId = selectId != 0 ? selectId : _group?.Id ?? 0;
            _groups = await _service.GetGroupsAsync(_auth.CurrentUsername);
            _groupPicker.ItemsSource = _groups.Select(item => item.Name).ToList();
            var index = _groups.FindIndex(item => item.Id == currentId);
            _groupPicker.SelectedIndex = index >= 0 ? index : (_groups.Count > 0 ? 0 : -1);
            _group = _groupPicker.SelectedIndex >= 0 ? _groups[_groupPicker.SelectedIndex] : null;
        }
        finally { _loading = false; }
        await RenderAsync();
    }

    private async Task RenderAsync()
    {
        _content.Children.Clear();
        _content.Children.Add(PageText("Prompt Comparisons", 22, FontAttributes.Bold, ThemeKey.PageText1));
        _content.Children.Add(PageText(
            "Compare any prompting methodology against any model. All inputs and rating criteria come from your group definitions.",
            13, FontAttributes.None, ThemeKey.PageText2));

        var groupRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 6
        };
        groupRow.Add(_groupPicker, 0, 0);
        var add = MakeButton("Add group", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        add.Clicked += async (_, _) =>
        {
            var item = new PromptComparisonGroup { Username = _auth.CurrentUsername };
            if (await ShowGroupEditorAsync(item)) await LoadGroupsAsync(item.Id);
        };
        groupRow.Add(add, 1, 0);
        var edit = MakeButton("Edit", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
        edit.IsEnabled = _group != null;
        edit.Clicked += async (_, _) =>
        {
            if (_group != null && await ShowGroupEditorAsync(_group)) await LoadGroupsAsync(_group.Id);
        };
        groupRow.Add(edit, 2, 0);
        var archive = MakeButton("Archive", ThemeKey.WarningBackground, ThemeKey.WarningText);
        archive.IsEnabled = _group != null;
        archive.Clicked += async (_, _) =>
        {
            if (_group == null || !await DisplayAlert("Archive Group", $"Archive '{_group.Name}'?", "Archive", "Cancel")) return;
            _group.Archived = true;
            await _service.SaveGroupAsync(_group);
            await LoadGroupsAsync();
        };
        groupRow.Add(archive, 3, 0);
        _content.Children.Add(groupRow);

        if (_group == null)
        {
            _content.Children.Add(PageText("Add a comparison group to begin.", 14, FontAttributes.None, ThemeKey.PageText2));
            return;
        }

        var tabs = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var name in new[] { "Targets", "Templates", "New batch", "Rate", "Compare", "Library" })
        {
            var selected = name;
            var button = MakeButton(
                name,
                _tab == name ? ThemeKey.ButtonPrimaryBackground : ThemeKey.NeutralButtonBackground,
                _tab == name ? ThemeKey.ButtonPrimaryText : ThemeKey.CardText1);
            button.Clicked += async (_, _) => { _tab = selected; await RenderAsync(); };
            tabs.Children.Add(button);
        }
        _content.Children.Add(tabs);

        switch (_tab)
        {
            case "Targets": await BuildTargetsAsync(); break;
            case "Templates": await BuildTemplatesAsync(); break;
            case "New batch": await BuildNewBatchAsync(); break;
            case "Rate": await BuildRateAsync(); break;
            case "Compare": await BuildCompareAsync(); break;
            case "Library": await BuildLibraryAsync(); break;
        }
    }

    private async Task BuildTargetsAsync()
    {
        var targets = await _service.GetTargetsAsync(_auth.CurrentUsername, _group!.Id);
        var add = MakeButton("Add target", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        add.HorizontalOptions = LayoutOptions.Fill;
        add.Clicked += async (_, _) =>
        {
            var item = new PromptComparisonTarget { Username = _auth.CurrentUsername, GroupId = _group.Id };
            if (await ShowTargetEditorAsync(item)) await RenderAsync();
        };
        _content.Children.Add(add);
        if (targets.Count == 0) _content.Children.Add(PageText("No targets yet.", 13, FontAttributes.None, ThemeKey.PageText2));
        foreach (var target in targets)
        {
            var body = new VerticalStackLayout { Spacing = 6 };
            body.Children.Add(CardText(TargetName(target), 16, FontAttributes.Bold, ThemeKey.CardText1));
            if (!string.IsNullOrWhiteSpace(target.Notes)) body.Children.Add(CardText(target.Notes, 13, FontAttributes.None, ThemeKey.CardText2));
            var buttons = ButtonRow();
            var edit = MakeButton("Edit", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
            edit.Clicked += async (_, _) => { if (await ShowTargetEditorAsync(target)) await RenderAsync(); };
            buttons.Children.Add(edit);
            var start = MakeButton("Start from best", ThemeKey.HighlightViolet, ThemeKey.HighlightVioletText);
            start.Clicked += async (_, _) => await ShowStartFromBestAsync(target, targets);
            buttons.Children.Add(start);
            var archive = MakeButton("Archive", ThemeKey.WarningBackground, ThemeKey.WarningText);
            archive.Clicked += async (_, _) =>
            {
                target.Archived = true;
                await _service.SaveTargetAsync(target);
                await RenderAsync();
            };
            buttons.Children.Add(archive);
            body.Children.Add(buttons);
            _content.Children.Add(Card(body));
        }
    }

    private async Task BuildTemplatesAsync()
    {
        var templates = await _service.GetTemplatesAsync(_auth.CurrentUsername, _group!.Id);
        var allTemplates = await _service.GetTemplatesAsync(_auth.CurrentUsername, _group.Id, includeArchived: true);
        var add = MakeButton("Add template", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        add.HorizontalOptions = LayoutOptions.Fill;
        add.Clicked += async (_, _) =>
        {
            var item = new PromptComparisonTemplate { Username = _auth.CurrentUsername, GroupId = _group.Id, CreatedDate = DateTime.UtcNow };
            if (await ShowTemplateEditorAsync(item, allTemplates)) await RenderAsync();
        };
        _content.Children.Add(add);
        if (templates.Count == 0) _content.Children.Add(PageText("No templates yet.", 13, FontAttributes.None, ThemeKey.PageText2));
        foreach (var template in templates)
        {
            var parent = allTemplates.FirstOrDefault(item => item.Id == template.ParentTemplateId);
            var placeholders = PromptComparisonService.DetectPlaceholders(template.TemplateText);
            var body = new VerticalStackLayout { Spacing = 5 };
            body.Children.Add(CardText(template.Name, 16, FontAttributes.Bold, ThemeKey.CardText1));
            body.Children.Add(CardText(
                placeholders.Count == 0 ? "Placeholders: none" : $"Placeholders: {string.Join(", ", placeholders.Select(value => "{" + value + "}"))}",
                12, FontAttributes.None, ThemeKey.CardText3));
            if (parent != null) body.Children.Add(CardText($"Variant of: {parent.Name}", 12, FontAttributes.None, ThemeKey.CardText2));
            if (!string.IsNullOrWhiteSpace(template.ApproachDescription)) body.Children.Add(CardText(template.ApproachDescription, 13, FontAttributes.None, ThemeKey.CardText2));
            var buttons = ButtonRow();
            var copy = MakeButton("Copy template", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
            copy.Clicked += async (_, _) => await Clipboard.SetTextAsync(template.TemplateText);
            buttons.Children.Add(copy);
            var edit = MakeButton("Edit", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
            edit.Clicked += async (_, _) => { if (await ShowTemplateEditorAsync(template, allTemplates)) await RenderAsync(); };
            buttons.Children.Add(edit);
            var archive = MakeButton("Archive", ThemeKey.WarningBackground, ThemeKey.WarningText);
            archive.Clicked += async (_, _) => { template.Archived = true; await _service.SaveTemplateAsync(template); await RenderAsync(); };
            buttons.Children.Add(archive);
            body.Children.Add(buttons);
            _content.Children.Add(Card(body));
        }
    }

    private async Task BuildNewBatchAsync()
    {
        var targets = await _service.GetTargetsAsync(_auth.CurrentUsername, _group!.Id);
        var templates = await _service.GetTemplatesAsync(_auth.CurrentUsername, _group.Id);
        if (targets.Count == 0 || templates.Count < 2)
        {
            _content.Children.Add(PageText("Add at least one target and two templates first.", 13, FontAttributes.None, ThemeKey.PageText2));
            return;
        }
        _content.Children.Add(PageText("Target", 13, FontAttributes.Bold, ThemeKey.PageText2));
        var targetPicker = MakePicker("Choose target");
        targetPicker.ItemsSource = targets.Select(TargetName).ToList();
        targetPicker.SelectedIndex = 0;
        _content.Children.Add(targetPicker);
        _content.Children.Add(PageText("Pick 2-6 templates", 13, FontAttributes.Bold, ThemeKey.PageText2));
        var selected = new HashSet<int>();
        foreach (var template in templates)
        {
            var check = new CheckBox();
            check.CheckedChanged += (_, args) => { if (args.Value) selected.Add(template.Id); else selected.Remove(template.Id); };
            var label = PageText(template.Name, 13, FontAttributes.None, ThemeKey.PageText1);
            label.VerticalOptions = LayoutOptions.Center;
            _content.Children.Add(new HorizontalStackLayout { Spacing = 6, Children = { check, label } });
        }
        var create = MakeButton("Fill values and create batch", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        create.HorizontalOptions = LayoutOptions.Fill;
        create.Clicked += async (_, _) =>
        {
            var picked = templates.Where(item => selected.Contains(item.Id)).ToList();
            if (picked.Count is < 2 or > 6)
            {
                await DisplayAlert("Choose Templates", "Choose between 2 and 6 templates.", "OK");
                return;
            }
            if (HaveSimilarTemplates(picked) &&
                !await DisplayAlert("Similar Templates", "Some selected templates share a parent or have nearly identical text. Continue anyway?", "Continue", "Review"))
                return;
            await ShowBatchValuesAsync(targets[targetPicker.SelectedIndex], picked);
        };
        _content.Children.Add(create);
    }

    private async Task BuildRateAsync()
    {
        var batches = await _service.GetBatchesAsync(_auth.CurrentUsername, _group!.Id);
        var targets = await _service.GetTargetsAsync(_auth.CurrentUsername, _group.Id, includeArchived: true);
        if (batches.Count == 0) { _content.Children.Add(PageText("No batches yet.", 13, FontAttributes.None, ThemeKey.PageText2)); return; }
        foreach (var batch in batches)
        {
            var target = targets.FirstOrDefault(item => item.Id == batch.TargetId);
            var body = new VerticalStackLayout { Spacing = 6 };
            body.Children.Add(CardText($"{TargetName(target)} - {batch.BatchDate.ToLocalTime():g}", 15, FontAttributes.Bold, ThemeKey.CardText1));
            var rate = MakeButton("Rate trials", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
            rate.Clicked += async (_, _) => await ShowRateBatchAsync(batch);
            body.Children.Add(rate);
            _content.Children.Add(Card(body));
        }
    }

    private async Task BuildCompareAsync()
    {
        var targets = await _service.GetTargetsAsync(_auth.CurrentUsername, _group!.Id);
        if (targets.Count == 0) { _content.Children.Add(PageText("No targets yet.", 13, FontAttributes.None, ThemeKey.PageText2)); return; }
        if (_compareTargetId == 0 || targets.All(item => item.Id != _compareTargetId)) _compareTargetId = targets[0].Id;
        var picker = MakePicker("Target");
        picker.ItemsSource = targets.Select(TargetName).ToList();
        picker.SelectedIndex = targets.FindIndex(item => item.Id == _compareTargetId);
        picker.SelectedIndexChanged += async (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            _compareTargetId = targets[picker.SelectedIndex].Id;
            await RenderAsync();
        };
        _content.Children.Add(picker);

        var actions = ButtonRow();
        var export = MakeButton("Export for improvement", ThemeKey.HighlightViolet, ThemeKey.HighlightVioletText);
        export.Clicked += async (_, _) =>
        {
            await Clipboard.SetTextAsync(await BuildImprovementPromptAsync(targets.First(item => item.Id == _compareTargetId)));
            await DisplayAlert("Copied", "The improvement prompt was copied.", "OK");
        };
        actions.Children.Add(export);
        var import = MakeButton("Import variants", ThemeKey.HighlightViolet, ThemeKey.HighlightVioletText);
        import.Clicked += async (_, _) => await ImportVariantsAsync(targets.First(item => item.Id == _compareTargetId));
        actions.Children.Add(import);
        _content.Children.Add(actions);

        var stats = await _service.GetTemplateStatisticsAsync(_auth.CurrentUsername, _group, _compareTargetId);
        _content.Children.Add(BuildComparisonGrid(stats, "Template comparison"));
        _content.Children.Add(PageText("By model", 17, FontAttributes.Bold, ThemeKey.PageText1));
        _content.Children.Add(await BuildByModelGridAsync(targets));
    }

    private async Task BuildLibraryAsync()
    {
        var targets = await _service.GetTargetsAsync(_auth.CurrentUsername, _group!.Id);
        if (targets.Count == 0) { _content.Children.Add(PageText("No targets yet.", 13, FontAttributes.None, ThemeKey.PageText2)); return; }
        if (_libraryTargetId == 0 || targets.All(item => item.Id != _libraryTargetId)) _libraryTargetId = targets[0].Id;
        var picker = MakePicker("Target");
        picker.ItemsSource = targets.Select(TargetName).ToList();
        picker.SelectedIndex = targets.FindIndex(item => item.Id == _libraryTargetId);
        picker.SelectedIndexChanged += async (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            _libraryTargetId = targets[picker.SelectedIndex].Id;
            await RenderAsync();
        };
        _content.Children.Add(picker);
        var minimum = MakeEntry("Minimum trials");
        minimum.Keyboard = Keyboard.Numeric;
        minimum.Text = Math.Max(1, _group.MinimumTrials).ToString(CultureInfo.InvariantCulture);
        var apply = MakeButton("Apply minimum", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
        apply.Clicked += async (_, _) =>
        {
            var text = (minimum.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (!int.TryParse(text, out var value) || value < 1) { await DisplayAlert("Invalid Minimum", "Enter a whole number of at least 1.", "OK"); return; }
            _group.MinimumTrials = value;
            await _service.SaveGroupAsync(_group);
            await RenderAsync();
        };
        _content.Children.Add(new HorizontalStackLayout { Spacing = 6, Children = { minimum, apply } });
        var stats = (await _service.GetTemplateStatisticsAsync(_auth.CurrentUsername, _group, _libraryTargetId))
            .Where(item => item.TrialCount >= _group.MinimumTrials && item.OverallAverage.HasValue)
            .OrderByDescending(item => item.OverallAverage).ToList();
        if (stats.Count == 0) { _content.Children.Add(PageText("No templates meet the minimum trial count.", 13, FontAttributes.None, ThemeKey.PageText2)); return; }
        for (var index = 0; index < stats.Count; index++)
        {
            var row = stats[index];
            var body = new VerticalStackLayout { Spacing = 5 };
            body.Children.Add(CardText(index == 0 ? $"Current best - {row.Template.Name}" : row.Template.Name, 15, FontAttributes.Bold, ThemeKey.CardText1));
            body.Children.Add(CardText($"Overall: {FormatScore(row.OverallAverage)} - Trials: {row.TrialCount}", 13, FontAttributes.None, ThemeKey.CardText2));
            var copy = MakeButton("Copy template", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
            copy.Clicked += async (_, _) => await Clipboard.SetTextAsync(row.Template.TemplateText);
            body.Children.Add(copy);
            _content.Children.Add(Card(body));
        }
    }

    private DataGridView BuildComparisonGrid(List<PromptTemplateStatistics> stats, string title)
    {
        var criteria = PromptComparisonService.ParseCriteria(_group!.CriteriaText);
        var headers = new List<string> { "Template", "Trials" };
        headers.AddRange(criteria.Select(item => item.Name));
        headers.AddRange(["Overall", "Best overall", "Last used"]);
        var rows = stats.Select(item =>
        {
            var row = new List<string> { item.Template.Name, item.TrialCount.ToString(CultureInfo.InvariantCulture) };
            row.AddRange(criteria.Select(criterion => FormatScore(item.CriterionAverages.GetValueOrDefault(criterion.Name))));
            row.Add(FormatScore(item.OverallAverage));
            row.Add(FormatScore(item.BestOverall));
            row.Add(item.LastUsed?.ToLocalTime().ToString("g") ?? "-");
            return row;
        }).ToList();
        var builder = DataGridView.Create(headers, rows).WithTitle(title).WithSorting().WithWrappedColumn("Template", 260)
            .WithSortableTextColumn("Template", index => stats[index].Template.Name)
            .WithSortableNumberColumn("Trials", index => stats[index].TrialCount)
            .WithSortableNumberColumn("Overall", index => stats[index].OverallAverage)
            .WithSortableNumberColumn("Best overall", index => stats[index].BestOverall)
            .WithSortableDateColumn("Last used", index => stats[index].LastUsed);
        foreach (var criterion in criteria)
        {
            var name = criterion.Name;
            builder.WithSortableNumberColumn(name, index => stats[index].CriterionAverages.GetValueOrDefault(name));
        }
        return builder.Build();
    }

    private async Task<DataGridView> BuildByModelGridAsync(List<PromptComparisonTarget> targets)
    {
        var templates = await _service.GetTemplatesAsync(_auth.CurrentUsername, _group!.Id);
        var statsByTarget = new Dictionary<int, Dictionary<int, PromptTemplateStatistics>>();
        foreach (var target in targets)
            statsByTarget[target.Id] = (await _service.GetTemplateStatisticsAsync(_auth.CurrentUsername, _group, target.Id))
                .ToDictionary(item => item.Template.Id);
        var headers = new List<string> { "Template" };
        headers.AddRange(targets.Select(TargetName));
        var rows = templates.Select(template =>
        {
            var row = new List<string> { template.Name };
            row.AddRange(targets.Select(target => FormatScore(statsByTarget[target.Id].GetValueOrDefault(template.Id)?.OverallAverage)));
            return row;
        }).ToList();
        var builder = DataGridView.Create(headers, rows).WithSorting().WithWrappedColumn("Template", 260)
            .WithSortableTextColumn("Template", index => templates[index].Name);
        foreach (var target in targets)
        {
            var captured = target;
            builder.WithSortableNumberColumn(TargetName(target), index => statsByTarget[captured.Id].GetValueOrDefault(templates[index].Id)?.OverallAverage);
        }
        return builder.Build();
    }

    private async Task<bool> ShowGroupEditorAsync(PromptComparisonGroup item)
    {
        var name = MakeEntry("Group name"); name.Text = item.Name;
        var notes = MakeEditor("Notes"); notes.Text = item.Notes;
        var criteria = MakeEditor("One criterion per line; optional Name | min-max"); criteria.Text = item.CriteriaText;
        var fields = MakeEditor("One batch field name per line"); fields.Text = item.BatchFieldsText;
        var form = Form(
            ("Name", name), ("Notes", notes), ("Criteria", criteria), ("Batch fields", fields));
        return await ShowFormAsync(item.Id == 0 ? "Add Comparison Group" : "Edit Comparison Group", form, async () =>
        {
            var parsedName = Text(name);
            if (parsedName.Length == 0) { await DisplayAlert("Name Required", "Enter a group name.", "OK"); return false; }
            item.Name = parsedName;
            item.Notes = Text(notes);
            item.CriteriaText = Text(criteria);
            item.BatchFieldsText = Text(fields);
            await _service.SaveGroupAsync(item);
            return true;
        });
    }

    private async Task<bool> ShowTargetEditorAsync(PromptComparisonTarget item)
    {
        var model = MakeEntry("Model name"); model.Text = item.ModelName;
        var version = MakeEntry("Version"); version.Text = item.Version;
        var notes = MakeEditor("Notes"); notes.Text = item.Notes;
        return await ShowFormAsync(item.Id == 0 ? "Add Target" : "Edit Target", Form(("Model name", model), ("Version", version), ("Notes", notes)), async () =>
        {
            if (Text(model).Length == 0) { await DisplayAlert("Model Required", "Enter a model name.", "OK"); return false; }
            item.ModelName = Text(model); item.Version = Text(version); item.Notes = Text(notes);
            await _service.SaveTargetAsync(item); return true;
        });
    }

    private async Task<bool> ShowTemplateEditorAsync(PromptComparisonTemplate item, List<PromptComparisonTemplate> templates)
    {
        var name = MakeEntry("Template name"); name.Text = item.Name;
        var approach = MakeEditor("Approach description"); approach.Text = item.ApproachDescription;
        var text = MakeEditor("Template text with any {placeholders}"); text.Text = item.TemplateText;
        var hypothesis = MakeEditor("Variant reason or hypothesis (optional)"); hypothesis.Text = item.VariantHypothesis;
        var parents = templates.Where(value => value.Id != item.Id).OrderBy(value => value.Name).ToList();
        var parent = MakePicker("Optional parent template");
        parent.ItemsSource = new[] { "No parent" }.Concat(parents.Select(value => value.Name)).ToList();
        parent.SelectedIndex = item.ParentTemplateId.HasValue ? parents.FindIndex(value => value.Id == item.ParentTemplateId.Value) + 1 : 0;
        return await ShowFormAsync(item.Id == 0 ? "Add Template" : "Edit Template", Form(
            ("Name", name), ("Approach", approach), ("Template text", text), ("Parent", parent), ("Reason / hypothesis", hypothesis)), async () =>
        {
            if (Text(name).Length == 0 || Text(text).Length == 0) { await DisplayAlert("Required Fields", "Name and template text are required.", "OK"); return false; }
            item.Name = Text(name); item.ApproachDescription = Text(approach); item.TemplateText = Text(text);
            item.ParentTemplateId = parent.SelectedIndex > 0 ? parents[parent.SelectedIndex - 1].Id : null;
            item.VariantHypothesis = Text(hypothesis);
            await _service.SaveTemplateAsync(item); return true;
        });
    }

    private async Task ShowStartFromBestAsync(PromptComparisonTarget destination, List<PromptComparisonTarget> targets)
    {
        var sources = targets.Where(item => item.Id != destination.Id).ToList();
        if (sources.Count == 0) { await DisplayAlert("Another Target Needed", "Add another target with rated trials first.", "OK"); return; }
        var source = MakePicker("Source target"); source.ItemsSource = sources.Select(TargetName).ToList(); source.SelectedIndex = 0;
        var count = MakeEntry("Number of templates"); count.Keyboard = Keyboard.Numeric; count.Text = "3";
        await ShowFormAsync("Start from Best", Form(("Ranked on", source), ("Top N", count)), async () =>
        {
            var countText = Text(count);
            if (!int.TryParse(countText, out var value) || value < 1) { await DisplayAlert("Invalid Number", "Enter a whole number of at least 1.", "OK"); return false; }
            var sourceTarget = sources[source.SelectedIndex];
            var created = await _service.CopyTopTemplatesAsync(_auth.CurrentUsername, _group!, sourceTarget.Id, value, TargetName(sourceTarget));
            await DisplayAlert("Templates Created", $"Created {created} starting template(s) for {TargetName(destination)}.", "OK");
            return true;
        });
    }

    private async Task ShowBatchValuesAsync(PromptComparisonTarget target, List<PromptComparisonTemplate> templates)
    {
        var placeholders = templates.SelectMany(item => PromptComparisonService.DetectPlaceholders(item.TemplateText))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var batchFields = PromptComparisonService.ParseFieldNames(_group!.BatchFieldsText);
        var placeholderEntries = placeholders.ToDictionary(name => name, _ => MakeEntry("Value"), StringComparer.OrdinalIgnoreCase);
        var batchEntries = batchFields.ToDictionary(name => name, _ => MakeEntry("Value"), StringComparer.OrdinalIgnoreCase);
        var form = new VerticalStackLayout { Spacing = 8 };
        if (placeholders.Count == 0) form.Children.Add(CardText("No placeholders in the selected templates.", 12, FontAttributes.None, ThemeKey.CardText2));
        foreach (var field in placeholderEntries) { form.Children.Add(CardText("{" + field.Key + "}", 12, FontAttributes.Bold, ThemeKey.CardText2)); form.Children.Add(field.Value); }
        foreach (var field in batchEntries) { form.Children.Add(CardText(field.Key, 12, FontAttributes.Bold, ThemeKey.CardText2)); form.Children.Add(field.Value); }
        (PromptComparisonBatch Batch, List<PromptComparisonTrial> Trials)? created = null;
        var saved = await ShowFormAsync("New Batch Values", form, async () =>
        {
            var placeholderValues = placeholderEntries.ToDictionary(item => item.Key, item => Text(item.Value), StringComparer.OrdinalIgnoreCase);
            var batchValues = batchEntries.ToDictionary(item => item.Key, item => Text(item.Value), StringComparer.OrdinalIgnoreCase);
            created = await _service.CreateBatchAsync(_auth.CurrentUsername, _group.Id, target.Id, templates, placeholderValues, batchValues);
            return true;
        });
        if (saved && created.HasValue)
            await ShowBatchExportAsync(created.Value.Batch, created.Value.Trials, templates);
    }

    private async Task ShowBatchExportAsync(PromptComparisonBatch batch, List<PromptComparisonTrial> trials, List<PromptComparisonTemplate> templates)
    {
        var body = new VerticalStackLayout { Spacing = 10 };
        for (var index = 0; index < trials.Count; index++)
        {
            var trial = trials[index];
            var template = templates.First(item => item.Id == trial.TemplateId);
            body.Children.Add(CardText($"{index + 1}. {template.Name}", 14, FontAttributes.Bold, ThemeKey.CardText1));
            body.Children.Add(CardText(trial.FilledPrompt, 13, FontAttributes.None, ThemeKey.CardText2));
            var copy = MakeButton($"Copy prompt {index + 1}", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
            copy.Clicked += async (_, _) => await Clipboard.SetTextAsync(trial.FilledPrompt);
            body.Children.Add(copy);
        }
        var all = MakeButton("Copy all", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        all.Clicked += async (_, _) => await Clipboard.SetTextAsync(string.Join("\n\n", trials.Select((trial, index) => $"PROMPT {index + 1}\n{trial.FilledPrompt}")));
        await ShowReadOnlyPopupAsync($"Batch {batch.Id}", body, all);
    }

    private async Task ShowRateBatchAsync(PromptComparisonBatch batch)
    {
        var trials = await _service.GetTrialsForBatchAsync(_auth.CurrentUsername, batch.Id);
        var templates = await _service.GetTemplatesAsync(_auth.CurrentUsername, _group!.Id, includeArchived: true);
        var criteria = PromptComparisonService.ParseCriteria(_group.CriteriaText);
        var scoreEntries = new Dictionary<int, Dictionary<string, Entry>>();
        var noteEditors = new Dictionary<int, Editor>();
        var body = new VerticalStackLayout { Spacing = 12 };
        foreach (var trial in trials)
        {
            var template = templates.FirstOrDefault(item => item.Id == trial.TemplateId);
            var existing = PromptComparisonService.ReadScores(trial.ScoresJson);
            var card = new VerticalStackLayout { Spacing = 6 };
            card.Children.Add(CardText(template?.Name ?? $"Template {trial.TemplateId}", 14, FontAttributes.Bold, ThemeKey.CardText1));
            var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (var criterion in criteria)
            {
                var entry = MakeEntry($"{criterion.Minimum:g}-{criterion.Maximum:g}"); entry.Keyboard = Keyboard.Numeric;
                if (existing.TryGetValue(criterion.Name, out var value)) entry.Text = value.ToString(CultureInfo.InvariantCulture);
                card.Children.Add(CardText($"{criterion.Name} ({criterion.Minimum:g}-{criterion.Maximum:g})", 12, FontAttributes.None, ThemeKey.CardText2));
                card.Children.Add(entry); entries[criterion.Name] = entry;
            }
            var notes = MakeEditor("Notes"); notes.Text = trial.Notes; card.Children.Add(CardText("Notes", 12, FontAttributes.None, ThemeKey.CardText2)); card.Children.Add(notes);
            scoreEntries[trial.Id] = entries; noteEditors[trial.Id] = notes;
            body.Children.Add(Card(card));
        }
        await ShowFormAsync("Rate Batch", body, async () =>
        {
            foreach (var trial in trials)
            {
                var merged = PromptComparisonService.ReadScores(trial.ScoresJson);
                foreach (var criterion in criteria)
                {
                    var valueText = Text(scoreEntries[trial.Id][criterion.Name]);
                    if (!double.TryParse(valueText, NumberStyles.Float, CultureInfo.InvariantCulture, out var score) || score < criterion.Minimum || score > criterion.Maximum)
                    {
                        await DisplayAlert("Invalid Score", $"{criterion.Name} must be between {criterion.Minimum:g} and {criterion.Maximum:g}.", "OK");
                        return false;
                    }
                    merged[criterion.Name] = score;
                }
                await _service.SaveTrialRatingAsync(trial, merged, Text(noteEditors[trial.Id]));
            }
            return true;
        }, saveText: "Save ratings", maximumWidth: 850, maximumHeight: 780);
    }

    private async Task<string> BuildImprovementPromptAsync(PromptComparisonTarget target)
    {
        var group = _group!;
        var stats = (await _service.GetTemplateStatisticsAsync(_auth.CurrentUsername, group, target.Id))
            .Where(item => item.TrialCount > 0).OrderByDescending(item => item.OverallAverage ?? double.MinValue).ToList();
        var batches = (await _service.GetBatchesAsync(_auth.CurrentUsername, group.Id)).Where(item => item.TargetId == target.Id).ToList();
        var batchIds = batches.Select(item => item.Id).ToHashSet();
        var trials = (await _service.GetTrialsAsync(_auth.CurrentUsername, group.Id)).Where(item => batchIds.Contains(item.BatchId)).ToList();
        var builder = new StringBuilder();
        builder.AppendLine("Analyze this prompt methodology comparison and propose 3-5 substantially different variants of the best templates.");
        builder.AppendLine($"Group: {group.Name}");
        builder.AppendLine($"Target: {TargetName(target)}");
        builder.AppendLine("Criteria:"); builder.AppendLine(group.CriteriaText);
        builder.AppendLine("Top performers:");
        foreach (var row in stats.Take(3)) AppendImprovementTemplate(builder, row, trials);
        builder.AppendLine("Bottom performers:");
        foreach (var row in stats.TakeLast(3)) AppendImprovementTemplate(builder, row, trials);
        builder.AppendLine("Return ONLY pipe rows. Do not use | inside a field; encode line breaks as \\n.");
        builder.AppendLine("VARIANT | Name | Parent template name | Approach description | Template text | Reason/hypothesis");
        return builder.ToString();
    }

    private static void AppendImprovementTemplate(StringBuilder builder, PromptTemplateStatistics row, List<PromptComparisonTrial> trials)
    {
        builder.AppendLine($"- {row.Template.Name} | overall {FormatScore(row.OverallAverage)} | trials {row.TrialCount}");
        builder.AppendLine($"  Approach: {row.Template.ApproachDescription}");
        builder.AppendLine($"  Template: {row.Template.TemplateText}");
        foreach (var note in trials.Where(item => item.TemplateId == row.Template.Id).Select(item => item.Notes).Where(value => !string.IsNullOrWhiteSpace(value)).Take(5))
            builder.AppendLine($"  Note: {note}");
    }

    private async Task ImportVariantsAsync(PromptComparisonTarget target)
    {
        var prompt = await BuildImprovementPromptAsync(target);
        await LlmTableImportFlow.RunAsync(this, new LlmTableImportRequest<ImportedVariant>
        {
            BuildPrompt = _ => prompt,
            CopiedMessage = "The improvement prompt was copied. Run it in your LLM, then paste the result.",
            PasteTitle = "Import Variants",
            PasteInstructions = "Paste the strict VARIANT pipe rows.",
            Parse = ParseVariants,
            ShowReview = true,
            ReviewTitle = "Review prompt variants",
            ReviewPrimaryText = item => item.Name,
            ReviewSecondaryText = item => $"Parent: {item.ParentName} - {item.Hypothesis}",
            ApplyButtonText = "Create selected variants",
            ApplyAsync = async rows =>
            {
                var templates = await _service.GetTemplatesAsync(_auth.CurrentUsername, _group!.Id, includeArchived: true);
                foreach (var row in rows)
                {
                    var parent = templates.FirstOrDefault(item => string.Equals(item.Name, row.ParentName, StringComparison.OrdinalIgnoreCase));
                    await _service.SaveTemplateAsync(new PromptComparisonTemplate
                    {
                        Username = _auth.CurrentUsername,
                        GroupId = _group.Id,
                        Name = row.Name,
                        ApproachDescription = row.Approach,
                        TemplateText = row.TemplateText,
                        ParentTemplateId = parent?.Id,
                        VariantHypothesis = row.Hypothesis,
                        CreatedDate = DateTime.UtcNow
                    });
                }
                await RenderAsync();
            }
        });
    }

    private static LlmTableParseResult<ImportedVariant> ParseVariants(string text) =>
        LlmTableImportFlow.ParsePipeRows<ImportedVariant>(text, (parts, line) =>
        {
            if (!string.Equals(parts[0].Trim(), "VARIANT", StringComparison.OrdinalIgnoreCase)) return new(false);
            if (parts.Length != 6) return new(true, Error: $"Line {line}: expected 6 pipe fields.");
            var values = parts.Skip(1).Select(value => value.Trim().Replace("\\n", "\n")).ToArray();
            if (values.Any(string.IsNullOrWhiteSpace)) return new(true, Error: $"Line {line}: every field is required.");
            return new(true, new ImportedVariant(values[0], values[1], values[2], values[3], values[4]));
        });

    private async Task<bool> ShowFormAsync(
        string title,
        View body,
        Func<Task<bool>> saveAsync,
        string saveText = "Save",
        double maximumWidth = 720,
        double maximumHeight = 720)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        var cancel = MakeButton("Cancel", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
        cancel.Clicked += (_, _) => { popup?.Close(); completion.TrySetResult(false); };
        var save = MakeButton(saveText, ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        save.Clicked += async (_, _) =>
        {
            if (!await saveAsync()) return;
            popup?.Close(); completion.TrySetResult(true);
        };
        var actions = ButtonRow(); actions.JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End; actions.Children.Add(cancel); actions.Children.Add(save);
        var header = CardText(title, 18, FontAttributes.Bold, ThemeKey.CardText1);
        popup = ViewportPopup.Show(this, body, actions, header, maximumWidth, maximumHeight);
        return await completion.Task;
    }

    private async Task ShowReadOnlyPopupAsync(string title, View body, params Button[] extraButtons)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        var close = MakeButton("Close", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
        close.Clicked += (_, _) => { popup?.Close(); completion.TrySetResult(true); };
        var actions = ButtonRow();
        foreach (var button in extraButtons) actions.Children.Add(button);
        actions.Children.Add(close);
        popup = ViewportPopup.Show(this, body, actions, CardText(title, 18, FontAttributes.Bold, ThemeKey.CardText1), 850, 760);
        await completion.Task;
    }

    private static VerticalStackLayout Form(params (string Label, View Input)[] fields)
    {
        var form = new VerticalStackLayout { Spacing = 8 };
        foreach (var field in fields) { form.Children.Add(CardText(field.Label, 12, FontAttributes.Bold, ThemeKey.CardText2)); form.Children.Add(field.Input); }
        return form;
    }

    private static Frame Card(View body) => (new Frame { Padding = 12, CornerRadius = 9, HasShadow = false, Content = body })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
        .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
    private static Label PageText(string text, double size, FontAttributes attributes, ThemeKey color) =>
        (new Label { Text = text, FontSize = size, FontAttributes = attributes, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, color, ThemeKey.PageText1, classifyPageText: true);
    private static Label CardText(string text, double size, FontAttributes attributes, ThemeKey color) =>
        (new Label { Text = text, FontSize = size, FontAttributes = attributes, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, color, ThemeKey.CardText1);
    private static Entry MakeEntry(string placeholder) => (new Entry { Placeholder = placeholder })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);
    private static Editor MakeEditor(string placeholder) => (new Editor { Placeholder = placeholder, AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 90 })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);
    private static Picker MakePicker(string title) => (new Picker { Title = title })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
    private static Button MakeButton(string text, ThemeKey background, ThemeKey foreground) =>
        (new Button { Text = text, CornerRadius = 7, Padding = new Thickness(10, 7) })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Button.TextColorProperty, foreground);
    private static FlexLayout ButtonRow() => new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
    private static string Text(InputView input) => (input.Text ?? "").ReplaceLineEndings("\n").Trim();
    private static string TargetName(PromptComparisonTarget? target) => target == null ? "Unknown target" : string.IsNullOrWhiteSpace(target.Version) ? target.ModelName : $"{target.ModelName} - {target.Version}";
    private static string FormatScore(double? value) => value.HasValue ? value.Value.ToString("0.##", CultureInfo.InvariantCulture) : "-";

    private static bool HaveSimilarTemplates(IReadOnlyList<PromptComparisonTemplate> templates)
    {
        for (var left = 0; left < templates.Count; left++)
        for (var right = left + 1; right < templates.Count; right++)
        {
            if (templates[left].ParentTemplateId.HasValue && templates[left].ParentTemplateId == templates[right].ParentTemplateId) return true;
            var a = Words(templates[left].TemplateText); var b = Words(templates[right].TemplateText);
            if (a.Count > 0 && b.Count > 0 && a.Intersect(b).Count() / (double)a.Union(b).Count() >= 0.85) return true;
        }
        return false;
    }
    private static HashSet<string> Words(string text) => text.ReplaceLineEndings("\n").Split([' ', '\n', '\t', '.', ',', ':', ';', '!', '?'], StringSplitOptions.RemoveEmptyEntries)
        .Select(value => value.ToLowerInvariant()).ToHashSet();

    private sealed record ImportedVariant(string Name, string ParentName, string Approach, string TemplateText, string Hypothesis);
}
