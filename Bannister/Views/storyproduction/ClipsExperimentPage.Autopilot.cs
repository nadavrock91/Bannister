using Bannister.Models;
using Bannister.Services;
using System.Globalization;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private event Action? FoundationChanged;
    private bool _refreshingFoundation, _foundationAgain;
    private async Task RefreshFoundationViewsAsync()
    {
        if (_refreshingFoundation) { _foundationAgain=true; return; }
        _refreshingFoundation=true;
        try {
            do {
                _foundationAgain=false;
                foreach(var group in _tabViews.Values.Where(v=>v.Ready && v.ParentId>0).GroupBy(v=>v.ParentId).ToList()) {
                    var data=await _service.GetFoundationSnapshotAsync(_auth.CurrentUsername,group.Key);
                    foreach(var view in group)view.Foundation=data;
                    foreach(var metric in await _service.GetPlatformDataForExperimentAsync(group.Key))PublishPlatformMetrics(group.Key,metric);
                    _pendingMetricSummaries.Add(group.Key);
                }
                FoundationChanged?.Invoke();
                await UpdateMetricSummariesAsync();
            } while(_foundationAgain);
        }
        catch(Exception ex){await StepActionErrorAsync("Could not load experiment foundations",ex);}
        finally{_refreshingFoundation=false;}
    }
    private void ObserveFoundation(View control,Action update)
    {
        control.Loaded+=(_,_)=>{FoundationChanged-=update;FoundationChanged+=update;update();};
        control.Unloaded+=(_,_)=>FoundationChanged-=update;
        update();
    }
    private List<(string Header,int Platform,VideoMetricSpec Metric)> SummaryFoundationColumns(IEnumerable<ClipsExperimentPlatform> platforms)
        => platforms.SelectMany(p=>(ViewState.Foundation?.Metrics.Specs??[]).Where(s=>!s.Retired && (!s.IsFixed || s.Window.Length>0))
            .Select(s=>($"{_redact(p.Name)} · {_redact(s.Name)}{(s.Window.Length>0?" ["+_redact(s.Window)+"]":"")} ({s.Aggregation})",p.Id,s))).ToList();
    private VideoMetricReading ReadFoundationAggregate(int itemId,int platform,VideoMetricSpec spec)
        => ClipsExperimentService.AggregateMetric(ViewState.Foundation?.Metrics??new([],[]),spec,_cachedPosts.Where(p=>p.ExperimentItemId==itemId).Select(p=>p.Id),platform);

    private View BuildCustomMetricFields(ClipsPost post,ClipsExperimentPlatform platform)
    {
        var view=ViewState;var row=new FlexLayout{Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap};
        var fields=new Dictionary<(string,string),NumericField>();
        var types=new Dictionary<(string,string),string>();
        ObserveFoundation(row,()=>{
            var specs=view.Foundation?.Metrics.Specs.Where(s=>!s.Retired && (!s.IsFixed||s.Window.Length>0)).ToList()??[];
            foreach(var pair in fields)pair.Value.Body.IsVisible=specs.Any(s=>s.Key==pair.Key.Item1 && s.Window==pair.Key.Item2);
            foreach(var spec in specs) {
                var key=(spec.Key,spec.Window);
                var value=view.Foundation!.Metrics.Readings.FirstOrDefault(r=>r.MetricKey==spec.Key && r.PostId==post.Id && r.PlatformId==platform.Id && r.Window==spec.Window);
                string text=value?.HasValue==true?value.Display:"";
                int index=row.Children.Count;
                if(fields.TryGetValue(key,out var field)){
                    if(types[key]==spec.Type || field.Dirty){field.SetLabel(ObservationLabel(spec));field.Sync(text);continue;}
                    index=row.Children.IndexOf(field.Body);row.Children.Remove(field.Body);
                }
                field=CreateObservationField(view,post,platform,spec,text);
                field.Body.Margin=new Thickness(0,0,10,0);fields[key]=field;types[key]=spec.Type;row.Children.Insert(index,field.Body);
            }
        });
        return row;
    }
    private string ObservationLabel(VideoMetricSpec spec)=>_redact($"{spec.Name}{(spec.Unit.Length>0?" ("+spec.Unit+")":"")}{(spec.Window.Length>0?" · "+spec.Window:"")}");
    private NumericField CreateObservationField(TabView view,ClipsPost post,ClipsExperimentPlatform platform,VideoMetricSpec spec,string text="")
        => new(ObservationLabel(spec),text,180,true,_service.IsReadOnly,
            value=>ClipsExperimentService.ValidateMetricInput(view.Foundation?.Metrics.Specs.FirstOrDefault(s=>s.Key==spec.Key && s.Window==spec.Window)??spec,value),async value=>{
                string key=Guid.NewGuid().ToString("N");var gate=FieldWriteGate(post.Id,platform.Id);await gate.WaitAsync();
                try{await _service.SaveMetricValueAsync(_auth.CurrentUsername,post.ExperimentId,spec.Key,post.Id,platform.Id,spec.Window,value,key);}
                finally{gate.Release();}
                await RefreshFoundationViewsAsync();
            },ex=>StepActionErrorAsync("Metric was not saved",ex),numeric:spec.Type is not ("text" or "boolean"));

    private View BuildMissingDataPanel(ClipsExperimentItem? item,ClipsPost? post=null)
    {
        var view=ViewState;var rows=new VerticalStackLayout{Spacing=5};
        var heading=MediaDialogs.Label("Missing data",ThemeKey.CardText1,15);rows.Children.Add(heading);
        var status=MediaDialogs.Label("",ThemeKey.CardText2,13);rows.Children.Add(status);
        if(item!=null && !_service.IsReadOnly)rows.Children.Add(SmallExperimentButton("Request data…",()=>RequestMetricAsync(item,view)));
        var fields=new Dictionary<(string,int),View>();
        ObserveFoundation(rows,()=>{
            var data=view.Foundation;if(data==null)return;
            var posts=post!=null?new[]{post}:view._cachedPosts.Where(p=>p.ExperimentItemId==item!.Id);
            var missing=ClipsExperimentService.MissingData(data,posts,view._platforms).ToList();
            var relevant=data.Requests.Where(r=>r.ExperimentItemId==(item?.Id??post?.ExperimentItemId)).ToList();
            int closed=data.Unavailable.Count(u=>relevant.Any(r=>r.Id==u.RequestId) && (post==null||u.PostId==post.Id));
            status.Text=$"{missing.Count} missing · {closed} marked not available"+(post==null && !posts.Any()?" · Requested fields will appear when posts are added.":"");
            foreach(var entry in fields)entry.Value.IsVisible=missing.Any(m=>m.Request.Id==entry.Key.Item1 && m.Post.Id==entry.Key.Item2);
            foreach(var m in missing) {
                var key=(m.Request.Id,m.Post.Id);if(fields.ContainsKey(key))continue;
                var line=new VerticalStackLayout{Spacing=3};
                line.Children.Add(MediaDialogs.Label(_redact($"{m.Post.Title} · {m.Platform.Name}"),ThemeKey.CardText2,13));
                if(!m.Metric.Retired)line.Children.Add(CreateObservationField(view,m.Post,m.Platform,m.Metric).Body);
                else line.Children.Add(MediaDialogs.Label(_redact(m.Metric.Name)+" · metric retired",ThemeKey.CardText2,14));
                if(!_service.IsReadOnly)line.Children.Add(SmallExperimentButton("Not available",async()=>{
                    await _service.MarkDataUnavailableAsync(_auth.CurrentUsername,m.Request.Id,m.Post.Id,Guid.NewGuid().ToString("N"));
                    await RefreshFoundationViewsAsync();
                }));
                fields[key]=line;rows.Children.Add(line);
            }
        });
        return rows;
    }
    private async Task RequestMetricAsync(ClipsExperimentItem item,TabView view)
    {
        var specs=view.Foundation?.Metrics.Specs.Where(s=>!s.Retired && !s.Derived).GroupBy(s=>s.Key).Select(g=>g.First()).ToList()??[];
        if(specs.Count==0||view._platforms.Count==0)throw new InvalidOperationException("Add a platform and metric first.");
        var metric=MediaDialogs.StylePicker(new Picker{Title="Metric"});foreach(var s in specs)metric.Items.Add(_redact(s.Name));metric.SelectedIndex=0;
        var platform=MediaDialogs.StylePicker(new Picker{Title="Platform"});foreach(var p in view._platforms)platform.Items.Add(_redact(p.Name));platform.SelectedIndex=0;
        var window=FoundationEditor("");metric.SelectedIndexChanged+=(_,_)=>{if(metric.SelectedIndex>=0)window.Text=specs[metric.SelectedIndex].Window;};window.Text=specs[0].Window;
        await FoundationDialogAsync("Request experiment data",new VerticalStackLayout{Spacing=8,Children={MediaDialogs.Label("Metric and platform",ThemeKey.CardText1,14),metric,platform,MediaDialogs.Label("Observation window (optional, e.g. 24h)",ThemeKey.CardText1,14),window}},async key=>{
            if(metric.SelectedIndex<0||platform.SelectedIndex<0)throw new ArgumentException("Choose a metric and platform.");
            await _service.CreateDataRequestAsync(_auth.CurrentUsername,item.Id,specs[metric.SelectedIndex].Key,view._platforms[platform.SelectedIndex].Id,window.Text,key);
            await RefreshFoundationViewsAsync();
        });
    }

    private View BuildAutopilotCard(ClipsExperimentItem item)
    {
        var view=ViewState;var body=new VerticalStackLayout{Spacing=6};
        if(item.ParentExperimentItemId is int parentId) {
            var parent=view._experimentItems.FirstOrDefault(i=>i.Id==parentId);
            body.Children.Add(MediaDialogs.Label($"Iteration {item.IterationNumber} · from {(parent==null?"missing experiment":"Exp "+parent.Number)}",ThemeKey.CardText1,14));
            if(parent!=null){var open=MakeButton("Open parent · Exp "+parent.Number,ThemeKey.SecondaryButtonBackground,ThemeKey.ButtonPrimaryText);
                open.Clicked+=async(_,_)=>{try{
                    var saved=(await _service.GetExperimentItemsAsync(_auth.CurrentUsername,item.ExperimentId)).FirstOrDefault(i=>i.Id==parentId);
                    if(saved==null)throw new InvalidOperationException("The parent experiment was deleted.");
                    // A read-only detail view must not register another expander under the page card's key.
                    ShowFoundationReadOnly("Parent experiment",new VerticalStackLayout{Spacing=8,Children={
                        MediaDialogs.Label(_redact($"Exp {saved.Number} · {saved.Title}"),ThemeKey.CardText1,17),
                        MediaDialogs.Label(FormatDateRange(saved),ThemeKey.CardText2,13),
                        MediaDialogs.Label(_redact(saved.Description),ThemeKey.CardText1,14)}});
                }catch(Exception ex){await StepActionErrorAsync("Could not open parent",ex);}};body.Children.Add(open);}
        }
        if(!_service.IsReadOnly && !item.IsDuplicate){
            body.Children.Add(SmallExperimentButton("New iteration…",async()=>{
                var title=FoundationEditor(item.Title);
                await FoundationDialogAsync("New iteration",title,async key=>{await _service.CreateIterationAsync(_auth.CurrentUsername,item.Id,title.Text??"",key);await RefreshExperimentTabsAsync();});
            }));
            body.Children.Add(SmallExperimentButton("Link earlier iteration…",async()=>{
                var candidates=view._experimentItems.Where(i=>!i.IsDuplicate && i.Number<item.Number).ToList();
                var selection=await MediaDialogs.ChooseAsync(this,"Parent experiment","Choose an earlier experiment in this track.",candidates.Select(i=>_redact($"Exp {i.Number} · {i.Title}")).ToArray());
                if(selection==null)return;var parent=candidates.First(i=>_redact($"Exp {i.Number} · {i.Title}")==selection);
                await _service.LinkIterationAsync(_auth.CurrentUsername,item.Id,parent.Id,Guid.NewGuid().ToString("N"));await RefreshExperimentTabsAsync();
            }));
        }
        var current=MediaDialogs.Label("",ThemeKey.CardText1,14);body.Children.Add(current);
        var versions=MakeButton("Versions (0)",ThemeKey.SecondaryButtonBackground,ThemeKey.ButtonPrimaryText);body.Children.Add(versions);
        ObserveFoundation(current,()=>{
            var all=view.Foundation?.Prompts.Where(p=>p.ExperimentItemId==item.Id).OrderByDescending(p=>p.Version).ToList()??[];
            versions.Text=$"Versions ({all.Count})";var latest=all.FirstOrDefault();
            current.Text=latest==null?"Editing prompt · no version yet":_redact($"Editing prompt · v{latest.Version} · {latest.Source}\n{latest.Text}");
        });
        versions.Clicked+=async(_,_)=>{try{
            var all=view.Foundation?.Prompts.Where(p=>p.ExperimentItemId==item.Id).OrderByDescending(p=>p.Version).ToList()??[];
            var list=new VerticalStackLayout{Spacing=12};foreach(var v in all)list.Children.Add(MediaDialogs.Label(_redact($"v{v.Version} · {v.CreatedAt.ToLocalTime():g} · {v.Source}{(v.JarvisSessionId!=null?" · Jarvis session "+v.JarvisSessionId:"")}\n{v.Text}"),ThemeKey.CardText1,14));
            if(all.Count==0)list.Children.Add(MediaDialogs.Label("No prompt versions yet.",ThemeKey.CardText1,14));ShowFoundationReadOnly("Immutable prompt versions",list);
        }catch(Exception ex){await StepActionErrorAsync("Could not show versions",ex);}};
        if(!_service.IsReadOnly)body.Children.Add(SmallExperimentButton("Edit prompt…",async()=>{
            var text=FoundationEditor(view.Foundation?.Prompts.Where(v=>v.ExperimentItemId==item.Id).OrderByDescending(v=>v.Version).FirstOrDefault()?.Text??"");
            await FoundationDialogAsync("Save a new prompt version",text,async key=>{await _service.AddEditingPromptVersionAsync(_auth.CurrentUsername,item.Id,text.Text??"","manual",key);await RefreshFoundationViewsAsync();});
        }));
        body.Children.Add(BuildMissingDataPanel(item));return body;
    }
    private static Editor FoundationEditor(string text)=>MediaDialogs.StyleEditor(new Editor{Text=text,AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=70});
    private void ShowFoundationReadOnly(string title,View content)
    {
        ViewportPopupHandle? popup=null;var close=MakeButton("Close",ThemeKey.SecondaryButtonBackground,ThemeKey.ButtonPrimaryText);close.Clicked+=(_,_)=>popup?.Close();
        popup=ViewportPopup.Show(this,content,close,MediaDialogs.Label(title,ThemeKey.CardText1,18));
    }
    private Task FoundationDialogAsync(string title,View content,Func<string,Task> save)
    {
        ViewportPopupHandle? popup=null;string key=Guid.NewGuid().ToString("N");
        var apply=MakeButton("Save",ThemeKey.ButtonPrimaryBackground,ThemeKey.ButtonPrimaryText);var cancel=MakeButton("Cancel",ThemeKey.SecondaryButtonBackground,ThemeKey.ButtonPrimaryText);
        var footer=new HorizontalStackLayout{Spacing=8,Children={cancel,apply}};cancel.Clicked+=(_,_)=>popup?.Close();
        apply.Clicked+=async(_,_)=>{if(!apply.IsEnabled)return;apply.IsEnabled=false;try{await save(key);popup?.Close();}catch(Exception ex){await StepActionErrorAsync("Could not save",ex);}finally{apply.IsEnabled=true;}};
        popup=ViewportPopup.Show(this,content,footer,MediaDialogs.Label(title,ThemeKey.CardText1,18));return Task.CompletedTask;
    }
    private async Task ManageCustomMetricsAsync()
    {
        var parent=await _service.GetActiveExperimentAsync(_track);if(parent==null)throw new InvalidOperationException("Create this track first.");
        var view=ViewState;view.Foundation=await _service.GetFoundationSnapshotAsync(_auth.CurrentUsername,parent.Id);
        var rows=new VerticalStackLayout{Spacing=8};
        ObserveFoundation(rows,()=>{
        rows.Children.Clear();
        foreach(var metric in (view.Foundation?.Metrics.Specs??[]).Where(s=>!s.IsFixed).GroupBy(s=>s.Key).Select(g=>g.First())) {
            var line=new VerticalStackLayout{Children={MediaDialogs.Label(_redact($"{metric.Name} · {metric.Type} / {metric.Aggregation} · {metric.Window}{(metric.Retired?" · retired":"")}"),ThemeKey.CardText1,14)}};
            if(!_service.IsReadOnly)line.Children.Add(SmallExperimentButton("Edit / retire…",()=>EditCustomMetricAsync(metric)));
            rows.Children.Add(line);
        }
        if(!_service.IsReadOnly)rows.Children.Add(SmallExperimentButton("Add custom metric",()=>EditCustomMetricAsync(null)));
        if(rows.Children.Count==0)rows.Children.Add(MediaDialogs.Label("No custom metrics yet.",ThemeKey.CardText1,14));
        });
        ShowFoundationReadOnly("Custom metrics · "+TrackLabel,rows);
    }
    private async Task EditCustomMetricAsync(VideoMetricSpec? spec)
    {
        string track=_track;string id=spec?.Key[7..]??Guid.NewGuid().ToString("N");
        var fields=new VerticalStackLayout{Spacing=5};
        Editor Add(string label,string text){fields.Children.Add(MediaDialogs.Label(label,ThemeKey.CardText1,14));var editor=FoundationEditor(text);fields.Children.Add(editor);return editor;}
        var name=Add("Name",spec?.Name??"");var meaning=Add("Meaning",spec?.Meaning??"");var unit=Add("Unit",spec?.Unit??"");
        var type=MediaDialogs.StylePicker(new Picker{Title="Type"});foreach(var s in new[]{"number","count","percent","seconds","text","boolean"})type.Items.Add(s);type.SelectedItem=spec?.Type??"number";fields.Children.Add(type);
        var min=Add("Minimum (optional)",spec?.Minimum?.ToString(CultureInfo.InvariantCulture)??"");var max=Add("Maximum (optional)",spec?.Maximum?.ToString(CultureInfo.InvariantCulture)??"");
        var aggregation=MediaDialogs.StylePicker(new Picker{Title="Aggregation"});foreach(var s in new[]{"average","sum","min","max","latest","count"})aggregation.Items.Add(s);aggregation.SelectedItem=spec?.Aggregation??"average";fields.Children.Add(aggregation);
        var window=Add("Observation window (optional)",spec?.Window??"");var retired=new CheckBox{IsChecked=spec?.Retired??false};fields.Children.Add(new HorizontalStackLayout{Children={retired,MediaDialogs.Label("Retired (keep values)",ThemeKey.CardText1,14)}});
        double? Limit(Editor editor){if(string.IsNullOrWhiteSpace(editor.Text))return null;if(double.TryParse(editor.Text.Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n))return n;throw new ArgumentException("Enter a valid numeric range.");}
        await FoundationDialogAsync("Custom metric",fields,async key=>{
            var definition=new VideoMetricDefinition{Id=id,Username=_auth.CurrentUsername,Track=track,Name=name.Text??"",Meaning=meaning.Text??"",Unit=unit.Text??"",Type=(string)type.SelectedItem,Minimum=Limit(min),Maximum=Limit(max),Aggregation=(string)aggregation.SelectedItem,ObservationWindow=window.Text??"",IsRetired=retired.IsChecked};
            if(spec==null)await _service.CreateMetricDefinitionAsync(definition,key);else await _service.SaveMetricDefinitionAsync(definition,key);
            await RefreshFoundationViewsAsync();
        });
    }
}
