using Bannister.Models;
using SQLite;
using System.Globalization;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public static IReadOnlyList<VideoMetricSpec> FixedMetricSpecs { get; } = new[] {
        "Retention3s", "Retention10s", "Retention20s", "Retention30s", "Retention60s", "CompletionPercent",
        "AverageWatchSeconds", "TotalViews", "Shares", "FollowersGained"
    }.Select(name => new VideoMetricSpec("fixed:"+name, name.StartsWith("Retention") ? name[9..]+" retention" : name switch {"AverageWatchSeconds"=>"Average watch time","CompletionPercent"=>"Completion","TotalViews"=>"Views","FollowersGained"=>"Followers gained",_=>name}, "Existing platform metric", name.Contains("Retention") || name == "CompletionPercent" ? "percent" : name == "AverageWatchSeconds" ? "seconds" : "count",
        name == "AverageWatchSeconds" ? "seconds" : name.Contains("Retention") || name == "CompletionPercent" ? "%" : "", 0,
        name.Contains("Retention") || name == "CompletionPercent" ? 100 : null, "average", "", true)).Concat(new[] {
            new VideoMetricSpec("fixed:SharesPerThousand","Shares per 1,000 views","Per-post shares / views × 1,000; unknown or zero views excluded","number","per 1,000 views",0,null,"average","",true,Derived:true),
            new VideoMetricSpec("fixed:FollowersPerThousand","Followers per 1,000 views","Per-post followers / views × 1,000; unknown or zero views excluded","number","per 1,000 views",0,null,"average","",true,Derived:true)
        }).ToList();

    public static VideoMetricSpec MetricSpec(VideoMetricDefinition d) => new("custom:"+d.Id,d.Name,d.Meaning,d.Type,d.Unit,d.Minimum,d.Maximum,d.Aggregation,d.ObservationWindow,false,d.IsRetired);
    public static string? ValidateMetricInput(VideoMetricSpec metric, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (metric.Type == "text") return null;
        if (metric.Type == "boolean") return bool.TryParse(text.Trim(),out _) ? null : "Enter true or false";
        if (!double.TryParse(text.Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out var value) || !double.IsFinite(value)) return "Enter a number";
        if (metric.Type is "count" or "seconds" && (!long.TryParse(text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out _) || value < 0)) return "Use non-negative whole digits";
        if (metric.Type == "percent" && (value < 0 || value > 100)) return "0–100";
        if (metric.Minimum.HasValue && value < metric.Minimum || metric.Maximum.HasValue && value > metric.Maximum) return $"Allowed range: {metric.Minimum?.ToString(CultureInfo.InvariantCulture) ?? "any"}–{metric.Maximum?.ToString(CultureInfo.InvariantCulture) ?? "any"}";
        if (metric.Key == "fixed:TotalViews" && value > int.MaxValue) return "Views exceed the supported range";
        return null;
    }
    private static VideoMetricValue ParseMetric(VideoMetricSpec spec, string text)
    {
        if (ValidateMetricInput(spec,text) is {} error) throw new ArgumentException(error);
        var row = new VideoMetricValue();
        if (string.IsNullOrWhiteSpace(text)) return row;
        if (spec.Type == "text") row.TextValue=text;
        else if (spec.Type == "boolean") row.BooleanValue=bool.Parse(text.Trim());
        else if (spec.Type is "count" or "seconds") row.CountValue=long.Parse(text.Trim(),CultureInfo.InvariantCulture);
        else row.NumberValue=double.Parse(text.Trim(),CultureInfo.InvariantCulture);
        return row;
    }
    public Task<VideoMetricDefinition> CreateMetricDefinitionAsync(VideoMetricDefinition value, string operationKey)
    {
        value=System.Text.Json.JsonSerializer.Deserialize<VideoMetricDefinition>(System.Text.Json.JsonSerializer.Serialize(value))!;
        value.Id=Hash(new {value.Username,operationKey,kind="metric-definition"});
        return SaveMetricDefinitionAsync(value,operationKey);
    }
    public Task<VideoMetricDefinition> SaveMetricDefinitionAsync(VideoMetricDefinition value, string operationKey)
    {
        // Do not mutate the caller's object or fingerprint generated timestamps.
        value=System.Text.Json.JsonSerializer.Deserialize<VideoMetricDefinition>(System.Text.Json.JsonSerializer.Serialize(value))!;
        value.Name=value.Name.Trim();value.NormalizedName=value.Name.ToUpperInvariant();value.ObservationWindow=NormalizeMetricWindow(value.ObservationWindow);
        return FoundationOperationAsync(value.Username,operationKey,"metric-definition",new {value.Id,value.Track,value.Name,value.Meaning,value.Type,value.Unit,value.Minimum,value.Maximum,value.Aggregation,value.ObservationWindow,value.IsRetired}, db => {
            VideoExperimentTracks.Validate(value.Track);
            value.Name=value.Name.Trim(); value.NormalizedName=value.Name.ToUpperInvariant(); value.ObservationWindow=NormalizeMetricWindow(value.ObservationWindow);
            if (value.Name.Length == 0 || value.Type is not ("number" or "count" or "percent" or "seconds" or "text" or "boolean") ||
                value.Aggregation is not ("average" or "sum" or "min" or "max" or "latest" or "count") ||
                (value.Type == "text" && value.Aggregation is not ("latest" or "count")) || value.Minimum > value.Maximum ||
                value.Minimum.HasValue && !double.IsFinite(value.Minimum.Value) || value.Maximum.HasValue && !double.IsFinite(value.Maximum.Value) ||
                value.CreatedBy is not ("manual" or "LLM")) throw new ArgumentException("Enter a name, supported type/aggregation and a valid range.");
            if(!value.IsRetired && db.Table<VideoMetricDefinition>().Where(d=>d.Username==value.Username && d.Track==value.Track && d.NormalizedName==value.NormalizedName && d.ObservationWindow==value.ObservationWindow && !d.IsRetired && d.Id!=value.Id).Count()>0)
                throw new ArgumentException("An active metric with this name and observation window already exists.");
            var old=db.Find<VideoMetricDefinition>(value.Id);
            if (old != null) {
                if (old.Username != value.Username || old.Track != value.Track) throw new InvalidOperationException("Metric belongs to another track or user.");
                var observations=db.Table<VideoMetricValue>().Where(v=>v.DefinitionId==value.Id).ToList();
                string key="custom:"+value.Id;
                bool requested=db.Table<VideoDataRequest>().Where(r=>r.MetricKey==key).Count()>0;
                if ((observations.Count>0 || requested) && (old.Type!=value.Type || old.Unit!=value.Unit || old.ObservationWindow!=value.ObservationWindow))
                    throw new InvalidOperationException("This metric has observations. Retire it and create a new definition to change its type, unit or default window.");
                foreach(var observation in observations) if (ValidateMetricInput(MetricSpec(value),Reading(observation).Display) is {} rangeError && Reading(observation).HasValue)
                    throw new ArgumentException("Existing observations would be outside the new range: "+rangeError);
                value.CreatedAt=old.CreatedAt; value.CreatedBy=old.CreatedBy; db.Update(value);
            } else db.Insert(value);
            return value;
        },d=>d.Id,(db,id)=>Existing<VideoMetricDefinition>(db,id),track:value.Track);
    }

    private static VideoMetricReading Reading(VideoMetricValue v) => new(v.MetricKey,v.PostId,v.PlatformId,v.ObservationWindow,v.NumberValue,v.CountValue,v.TextValue,v.BooleanValue,v.MeasuredAt);
    private static VideoMetricSpec ResolveMetric(SQLiteConnection db,string username,string track,string key)
    {
        if(FixedMetricSpecs.FirstOrDefault(s=>s.Key==key) is {} fixedSpec) return fixedSpec;
        var d=key.StartsWith("custom:",StringComparison.Ordinal) ? db.Find<VideoMetricDefinition>(key[7..]) : null;
        if(d==null || d.Username!=username || d.Track!=track) throw new ArgumentException("Unknown metric in this track.");
        return MetricSpec(d);
    }
    public Task<VideoMetricValue> SaveMetricValueAsync(string username,int collectionId,string metricKey,int postId,int platformId,string? window,string text,string operationKey,DateTime? measuredAt=null)
        => FoundationOperationAsync(username,operationKey,"metric-value",new{collectionId,metricKey,postId,platformId,window=NormalizeMetricWindow(window),text,measuredAt},db=>{
            var collection=OwnedCollection(db,collectionId); var post=Existing<ClipsPost>(db,postId); var platform=Existing<ClipsExperimentPlatform>(db,platformId);
            if(post.ExperimentId!=collectionId || platform.ExperimentId!=collectionId) throw new ArgumentException("Post and platform must belong to this track.");
            var spec=ResolveMetric(db,username,collection.Track,metricKey);
            if(spec.Derived) throw new ArgumentException("This metric is calculated. Enter its raw count and views instead.");
            if(spec.Retired) throw new InvalidOperationException("This metric is retired.");
            var v=ParseMetric(spec,text); v.Id=Hash(new{username,metricKey,postId,platformId,window=NormalizeMetricWindow(window)});
            v.Username=username; v.MetricKey=metricKey; v.DefinitionId=spec.IsFixed?null:metricKey[7..]; v.PostId=postId; v.PlatformId=platformId;
            v.ObservationWindow=NormalizeMetricWindow(window); v.MeasuredAt=measuredAt??DateTime.UtcNow;
            if(spec.IsFixed && v.ObservationWindow.Length==0) {
                var row=db.Table<ClipsPostPlatformData>().Where(p=>p.PostId==postId && p.PlatformId==platformId).ToList().OrderByDescending(p=>p.UpdatedDate).FirstOrDefault()??new(){PostId=postId,PlatformId=platformId};
                var property=typeof(ClipsPostPlatformData).GetProperty(metricKey[6..])!;
                object? n=property.PropertyType==typeof(int?) ? (object?)(v.CountValue.HasValue?(int?)checked((int)v.CountValue.Value):null) : property.PropertyType==typeof(long?) ? v.CountValue : v.NumberValue;
                property.SetValue(row,n); row.UpdatedDate=v.MeasuredAt; if(row.Id==0)db.Insert(row);else db.Update(row);
            }
            // A receipt snapshot also makes a retry return the original observation, even after subsequent edits.
            db.InsertOrReplace(v); return v;
        },v=>System.Text.Json.JsonSerializer.Serialize(v),(db,json)=>System.Text.Json.JsonSerializer.Deserialize<VideoMetricValue>(json)!,collectionId);

    public async Task<VideoMetricSnapshot> GetMetricSnapshotAsync(string username,int collectionId,bool includeRetired=false)
    {
        var db=await FoundationReadAsync(); var collection=await db.FindAsync<ClipsExperiment>(collectionId)??throw new ArgumentException("Track missing.");
        var definitions=await db.Table<VideoMetricDefinition>().Where(d=>d.Username==username && d.Track==collection.Track).ToListAsync();
        var specs=FixedMetricSpecs.Concat(definitions.Where(d=>includeRetired||!d.IsRetired).Select(MetricSpec)).ToList();
        var readings=new List<VideoMetricReading>();
        var fixedRows=await db.QueryAsync<ClipsPostPlatformData>("SELECT m.* FROM ClipsPostPlatformData m JOIN ClipsPost p ON p.Id=m.PostId WHERE p.ExperimentId=?",collectionId);
        foreach(var row in fixedRows.GroupBy(r=>(r.PostId,r.PlatformId)).Select(g=>g.OrderByDescending(r=>r.UpdatedDate).First()))
            foreach(var spec in FixedMetricSpecs.Where(s=>!s.Derived)) {
                object? value=typeof(ClipsPostPlatformData).GetProperty(spec.Key[6..])!.GetValue(row);
                readings.Add(new(spec.Key,row.PostId,row.PlatformId,"",value is double n?n:null,value is long l?l:value is int i?i:null,null,null,row.UpdatedDate));
            }
        foreach(var row in fixedRows.GroupBy(r=>(r.PostId,r.PlatformId)).Select(g=>g.OrderByDescending(r=>r.UpdatedDate).First())) {
            foreach(var rate in new[]{("fixed:SharesPerThousand",row.Shares),("fixed:FollowersPerThousand",row.FollowersGained)})
                readings.Add(new(rate.Item1,row.PostId,row.PlatformId,"",row.TotalViews>0 && rate.Item2.HasValue?1000d*rate.Item2.Value/row.TotalViews.Value:null,null,null,null,row.UpdatedDate));
        }
        var values=await db.QueryAsync<VideoMetricValue>("SELECT v.* FROM video_metric_values v JOIN ClipsPost p ON p.Id=v.PostId WHERE v.Username=? AND p.ExperimentId=?",username,collectionId);
        // Current fixed values always come from their original store; windowed fixed observations live here.
        readings.AddRange(values.Where(v=>v.DefinitionId!=null || v.ObservationWindow.Length>0).Select(Reading));
        var windows=await db.QueryAsync<VideoDataRequest>("SELECT r.* FROM video_data_requests r JOIN ClipsExperimentItem i ON i.Id=r.ExperimentItemId WHERE r.Username=? AND i.ExperimentId=?",username,collectionId);
        foreach(var key in readings.Select(r=>(r.MetricKey,r.Window)).Concat(windows.Select(r=>(r.MetricKey,r.ObservationWindow))).Distinct()) {
            if(specs.Any(s=>s.Key==key.MetricKey && s.Window==key.Item2))continue;
            var basis=specs.FirstOrDefault(s=>s.Key==key.MetricKey); if(basis!=null)specs.Add(basis with{Window=key.Item2});
        }
        return new(specs,readings);
    }
    public static VideoMetricReading AggregateMetric(VideoMetricSnapshot data,VideoMetricSpec metric,IEnumerable<int> postIds,int platformId)
    {
        var ids=postIds.ToHashSet(); var values=data.Readings.Where(v=>v.MetricKey==metric.Key && v.PlatformId==platformId && v.Window==metric.Window && ids.Contains(v.PostId) && v.HasValue).ToList();
        if(values.Count==0)return new(metric.Key,0,platformId,metric.Window,null,null,null,null,null);
        if(metric.Aggregation=="latest")return values.OrderByDescending(v=>v.MeasuredAt).First();
        if(metric.Aggregation=="count")return new(metric.Key,0,platformId,metric.Window,null,values.Count,null,null,null);
        var numbers=values.Where(v=>v.Numeric.HasValue).Select(v=>v.Numeric!.Value).ToList();
        double? result=numbers.Count==0?null:metric.Aggregation switch{"sum"=>numbers.Sum(),"min"=>numbers.Min(),"max"=>numbers.Max(),_=>numbers.Average()};
        return new(metric.Key,0,platformId,metric.Window,result,null,null,null,null);
    }
    public Task<VideoDataRequest> CreateDataRequestAsync(string username,int itemId,string metricKey,int platformId,string? window,string operationKey)
        => FoundationOperationAsync(username,operationKey,"data-request",new{itemId,metricKey,platformId,window=NormalizeMetricWindow(window)},db=>{
            var item=OwnedItem(db,username,itemId);var collection=OwnedCollection(db,item.ExperimentId);var p=Existing<ClipsExperimentPlatform>(db,platformId);
            if(p.ExperimentId!=item.ExperimentId)throw new ArgumentException("Choose a platform in this track.");
            var spec=ResolveMetric(db,username,collection.Track,metricKey); if(spec.Retired || spec.Derived)throw new ArgumentException("Choose an active raw metric; derived rates need counts and views.");
            string w=NormalizeMetricWindow(window);
            var old=db.Table<VideoDataRequest>().Where(r=>r.ExperimentItemId==itemId && r.MetricKey==metricKey && r.PlatformId==platformId && r.ObservationWindow==w).FirstOrDefault();
            if(old!=null)return old;
            var row=new VideoDataRequest{Username=username,ExperimentItemId=itemId,MetricKey=metricKey,PlatformId=platformId,ObservationWindow=w}; db.Insert(row);return row;
        },r=>r.Id,(db,id)=>Existing<VideoDataRequest>(db,id));
    public Task<VideoDataUnavailable> MarkDataUnavailableAsync(string username,string requestId,int postId,string operationKey)
        => FoundationOperationAsync(username,operationKey,"data-unavailable",new{requestId,postId},db=>{
            var request=Existing<VideoDataRequest>(db,requestId);var post=Existing<ClipsPost>(db,postId);OwnedItem(db,username,request.ExperimentItemId);
            if(request.Username!=username || post.ExperimentItemId!=request.ExperimentItemId)throw new ArgumentException("The post is not part of this request.");
            string id=Hash(new{requestId,postId});var old=db.Find<VideoDataUnavailable>(id);if(old!=null)return old;
            var row=new VideoDataUnavailable{Id=id,Username=username,RequestId=requestId,PostId=postId};db.Insert(row);return row;
        },r=>r.Id,(db,id)=>Existing<VideoDataUnavailable>(db,id));
    public static IReadOnlyList<VideoMissingDatum> MissingData(VideoFoundationSnapshot snapshot,IEnumerable<ClipsPost> posts,IEnumerable<ClipsExperimentPlatform> platforms)
    {
        var result=new List<VideoMissingDatum>();var ps=platforms.ToDictionary(p=>p.Id);
        foreach(var request in snapshot.Requests)foreach(var post in posts.Where(p=>p.ExperimentItemId==request.ExperimentItemId)) {
            if(snapshot.Unavailable.Any(u=>u.RequestId==request.Id && u.PostId==post.Id) || snapshot.Metrics.Readings.Any(r=>r.MetricKey==request.MetricKey && r.PostId==post.Id && r.PlatformId==request.PlatformId && r.Window==request.ObservationWindow && r.HasValue))continue;
            var spec=snapshot.Metrics.Specs.FirstOrDefault(s=>s.Key==request.MetricKey);if(spec!=null && ps.TryGetValue(request.PlatformId,out var platform))result.Add(new(request,post,platform,spec with{Window=request.ObservationWindow}));
        }
        return result;
    }
}
