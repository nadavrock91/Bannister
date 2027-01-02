using Bannister.Models;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public static ConsultJarvisLinkedEvidence AddFoundationEvidence(ConsultJarvisLinkedEvidence evidence, VideoFoundationSnapshot data,
        IReadOnlyList<ClipsExperimentItem> items, IReadOnlyList<ClipsPost> posts, IReadOnlyList<ClipsExperimentPlatform> platforms)
    {
        var lines=new List<string>();
        foreach(var spec in data.Metrics.Specs.Where(s=>!s.IsFixed && !s.Retired))
            lines.Add($"METRIC {spec.Key}: {spec.Name}; meaning={spec.Meaning}; type={spec.Type}; unit={spec.Unit}; range={spec.Minimum}..{spec.Maximum}; aggregation={spec.Aggregation}; window={spec.Window} (empty window means current, never infer another window)");
        foreach(var item in items) {
            var ids=posts.Where(p=>p.ExperimentItemId==item.Id).Select(p=>p.Id).ToList();
            if(item.ParentExperimentItemId.HasValue)lines.Add($"VE-EXP{item.Id}: iteration {item.IterationNumber}, parent VE-EXP{item.ParentExperimentItemId}");
            var prompt=data.Prompts.Where(p=>p.ExperimentItemId==item.Id).OrderByDescending(p=>p.Version).FirstOrDefault();
            if(prompt!=null)lines.Add($"VE-EXP{item.Id}: editing prompt v{prompt.Version}, source={prompt.Source}, created={prompt.CreatedAt:O}");
            foreach(var platform in platforms)foreach(var spec in data.Metrics.Specs.Where(s=>!s.Retired && (!s.IsFixed || s.Window.Length>0))) {
                var aggregate=AggregateMetric(data.Metrics,spec,ids,platform.Id);
                if(aggregate.HasValue)lines.Add($"VE-EXP{item.Id} / {platform.Name}: {spec.Name} [{spec.Window}] {spec.Aggregation}={aggregate.Display} {spec.Unit}; measured posts={data.Metrics.Readings.Count(r=>ids.Contains(r.PostId)&&r.PlatformId==platform.Id&&r.MetricKey==spec.Key&&r.Window==spec.Window&&r.HasValue)}");
            }
            var missing=MissingData(data,posts.Where(p=>p.ExperimentItemId==item.Id),platforms);
            foreach(var request in data.Requests.Where(r=>r.ExperimentItemId==item.Id))lines.Add($"VE-EXP{item.Id}: requested {request.MetricKey} / platform {request.PlatformId} / window {request.ObservationWindow}; missing posts={missing.Count(m=>m.Request.Id==request.Id)}; unavailable={data.Unavailable.Count(u=>u.RequestId==request.Id)}");
        }
        return evidence with { Sections=evidence.Sections.Concat(new[]{new ConsultJarvisEvidenceSection("VE-AUTOPILOT","Iteration lineage, custom/windowed metrics and requested data",string.Join("\n",lines.DefaultIfEmpty("No custom metrics or data requests recorded.")),lines.Count)}).ToList() };
    }
}
