using Bannister.Models;

namespace Bannister.Services;

internal static partial class WebsiteWorkflowProvider
{
    internal static void UpgradeReleaseSteps(SQLite.SQLiteConnection db, DevWorkflow workflow)
    {
        var steps = db.Table<DevWorkflowStep>().Where(s => s.WorkflowId == workflow.Id && s.Username == workflow.Username)
            .OrderBy(s => s.SortOrder).ThenBy(s => s.Id).ToList();
        var deploy = steps.FindIndex(s => s.StepType == "Website Builder/Deploy");
        if (deploy < 0 || deploy+1 >= steps.Count) return;
        var verify = steps[deploy+1];
        if (verify.StepType != "Website Builder/Choose branch" || verify.Text != "Accept deployment?" ||
            !string.IsNullOrEmpty(steps[deploy].ApprovedNext) || !string.IsNullOrEmpty(steps[deploy].RejectedNext)) return;
        int fix = steps.FindIndex(s => s.StepType == "Copy" && s.InputName == "prompt" && s.ApprovedNext ==
            (steps.FindIndex(p => p.Parser == "Website Builder/Commit message")+1).ToString());
        if (fix < 0) return;
        int insertion = deploy+1;
        string? Shift(string? target) => int.TryParse(target,out int n) && n > insertion ? (n+1).ToString() : target;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            step.ApprovedNext = Shift(step.ApprovedNext);
            step.RejectedNext = Shift(step.RejectedNext);
            step.SortOrder = i < insertion ? i : i+1;
            if (i == deploy)
            {
                step.ApprovedNext = (insertion+2).ToString();
                step.RejectedNext = (insertion+1).ToString();
            }
            if (step == verify)
            {
                step.StepType = "Website Builder/Verify deployment";
                step.Text = "Check deployment";
                step.RejectedNext = Shift((fix+1).ToString());
            }
            db.Update(step);
        }
        db.Insert(new DevWorkflowStep { Username = workflow.Username, WorkflowId = workflow.Id, SortOrder = insertion,
            StepType = "Copy", InputName = "diagnosisPrompt", Text = "Copy deployment diagnosis prompt", ApprovedNext = (deploy+1).ToString() });
    }
    internal static List<DevWorkflowStep> TemplateSteps()
    {
        const string provider = "Website Builder/";
        var definitions = new List<(string Key, DevWorkflowStep Step, string? Yes, string? No)>();
        void Add(string key, string type, string text, string? yes = null, string? no = null,
            string? parser = null, string? input = null) => definitions.Add((key,
                new DevWorkflowStep { StepType = type, Text = text, Parser = parser, InputName = input }, yes,no));
        void Gate(string key,string question,string yes,string no) => Add(key,provider+"Choose branch",question,yes,no);
        void Act(string key,string name,string? next = null) => Add(key,provider+name,name,next);
        void Paste(string key,string name,string? next = null) => Add(key,"Paste & Apply",name,next,parser:provider+name);
        void Copy(string key,string input,string next) => Add(key,"Copy","Copy "+input,next,input:input);
        Gate("single?", "Plan a single task?", "single","batch?");
        Act("single","Single task","copyPlan");
        Gate("batch?", "Use QA batch?", "interactive?","manual?");
        Gate("interactive?", "Choose QA items interactively?", "pick","sample");
        Act("pick","Pick QA items","copyPlan");
        Act("sample","Sample QA items","copyPlan");
        Gate("manual?", "Enter a manual task?", "manual","focus?");
        Paste("manual","Manual task","copyPlan");
        Gate("focus?", "Start a new missing-feature focus?", "start","progress?");
        Act("start","Start focus","progress?");
        Gate("progress?", "Collect progress QA?", "focusQA","focusArc");
        Act("focusQA","Focus QA");
        Copy("copyFocusQA","prompt","progress");
        Paste("progress","Save focus progress","focusArc");
        Act("focusArc","Focused arc","copyPlan");
        Copy("copyPlan","prompt","plan");
        Paste("plan","Import plan","cleanup?");
        Gate("cleanup?", "Clean this plan?", "cleanupPrompt","execute");
        Act("cleanupPrompt","Cleanup prompt");
        Copy("copyCleanup","promptForCleanup","clean");
        Paste("clean","Clean plan","execute");
        Copy("execute","prompt","commitMessage");
        Paste("commitMessage","Commit message","verify?");
        Gate("verify?", "Verify Codex output against QA picks?", "verifyPrompt","commit");
        Paste("verifyPrompt","Verify output prompt");
        Copy("copyVerify","verificationPrompt","review");
        Paste("review","Verification items");
        Act("apply","Apply verification","commit");
        Act("commit","Commit and push");
        Add("deploy",provider+"Deploy","Deploy","accept?","diagnose");
        Copy("diagnose","diagnosisPrompt","deploy");
        Add("accept?",provider+"Verify deployment","Check deployment","complete","execute");
        Act("complete","Complete website task");
        Gate("finish?", "Mark the active missing feature done?", "finish","abandon?");
        Act("finish","Finish focus","journal?");
        Gate("abandon?", "Abandon the active focus?", "abandon","journal?");
        Act("abandon","Abandon focus","journal?");
        Gate("journal?", "Record a commit statement?", "journal","stuck?");
        Paste("journal","Record commit statement","stuck?");
        Gate("stuck?", "Import stuck analysis?", "stuck","end");
        Paste("stuck","Import stuck analysis","end");
        Add("end","Manual","Website workflow finished");
        var index = definitions.Select((d,i) => (d.Key,N:(i+1).ToString())).ToDictionary(x=>x.Key,x=>x.N);
        for (int i=0;i<definitions.Count;i++)
        {
            var (key,step,yes,no) = definitions[i];
            step.SortOrder = i;
            step.ApprovedNext = yes == null ? null : index[yes];
            step.RejectedNext = no == null ? null : index[no];
            // EMPTY resets to the planning menu on approval of the cleanup reply.
            if (key == "clean") step.RejectedNext = index["single?"];
        }
        return definitions.Select(d=>d.Step).ToList();
    }
}
