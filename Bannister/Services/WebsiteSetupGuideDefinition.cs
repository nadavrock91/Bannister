namespace Bannister.Services;

public enum WebsiteSetupActionKind { ExternalLink, CreateProjectFolder, OpenProjectFolder }

public sealed record WebsiteSetupAction(
    string Label, WebsiteSetupActionKind Kind, string Payload = "");

public sealed record WebsiteSetupStep(
    string Key,
    string Title,
    string Text,
    IReadOnlyList<WebsiteSetupAction> Actions);

public static class WebsiteSetupGuideDefinition
{
    private static WebsiteSetupAction Link(string label, string url) =>
        new(label, WebsiteSetupActionKind.ExternalLink, url);

    public static IReadOnlyList<WebsiteSetupStep> Steps { get; } =
    [
        new("node", "Install Node.js", """
Node.js is the runtime that lets you install and run Codex CLI. Download the LTS (Long Term Support) version for your operating system. Run the installer with default options. After installation, restart any open terminal or command prompt.

On Windows: open Command Prompt and type 'node --version' to verify. You should see a version number like v20.x.x.
""",
            [Link("Download Node.js", "https://nodejs.org/")]),
        new("openai-account", "Create OpenAI Account & Get API Key", """
Codex uses OpenAI's API, which requires an OpenAI platform account (different from a regular ChatGPT account). You'll add credits and create an API key.

1. Sign up or log in at platform.openai.com
2. Go to Billing - add a payment method and prepay $10-20 in credits to start
3. Go to Billing - Limits - set a hard spending limit (e.g. $50/month) as a safety net
4. Go to API Keys - Create new secret key - copy and save it securely (you can't view it again later)

Codex usage costs vary by what you ask it to do, typically $0.05 to $1 per coding session.
""",
            [Link("OpenAI Platform", "https://platform.openai.com/")]),
        new("codex-install", "Install Codex CLI", """
With Node.js installed, open a terminal (Command Prompt on Windows, Terminal on Mac/Linux) and run:

    npm install -g @openai/codex

The -g flag installs Codex globally so you can run it from any folder.

After install, verify it works:

    codex --version

If you see a version number, Codex is installed. If you get 'command not found', restart your terminal and try again.
""",
            [Link("Codex CLI Documentation", "https://github.com/openai/codex")]),
        new("codex-login", "Configure Codex with Your API Key", """
Codex needs your OpenAI API key to make requests. In the same terminal, run:

    codex login

Follow the prompts to paste in your API key. Codex stores it locally for future sessions.

Alternative: you can set the OPENAI_API_KEY environment variable permanently in your system settings if you prefer. Codex will pick it up automatically.

Verify the setup works by running 'codex' to open Codex in interactive mode. Type 'exit' to quit.
""", []),
        new("vscode", "Install VS Code", """
Codex edits files in your project folder, but you'll also want to look at and edit those files yourself. VS Code is free, popular, and works well alongside Codex.

Download and install with default options. Open VS Code at least once to make sure it launches.
""",
            [Link("Download VS Code", "https://code.visualstudio.com/")]),
        new("git", "Install Git", """
Git is the version control system that tracks changes to your code and lets you push it to GitHub for hosting. Codex and most modern workflows assume Git is installed.

Download and install with default options. After install, open a new terminal and verify:

    git --version

Then configure Git with your name and email - these get attached to every commit you make:

    git config --global user.name "Your Name"
    git config --global user.email "your@email.com"

Use the same email you'll use for your GitHub account.
""",
            [Link("Download Git", "https://git-scm.com/downloads")]),
        new("github-account", "Create GitHub Account", """
GitHub stores your code remotely and connects to your hosting provider for one-click deployment. It's free for both public and private repositories.

Sign up with the same email you used in your Git config (previous step). Pick a username - you'll use this in URLs and when pushing code.
""",
            [Link("Sign up for GitHub", "https://github.com/signup")]),
        new("domain", "Buy a Domain Name", """
Decide on the domain you want to buy. Domains typically cost $10-15/year for a .com.

Bannister's main Website Builder page has a Go to GoDaddy button in the Step 2 section when an idea is loaded. You can also pick from other registrars below:

- GoDaddy - common, easy interface
- Namecheap - often cheaper renewal prices
- Porkbun - low prices, good interface
- Cloudflare Registrar - sells at cost, no markup

After purchase, return to Bannister's Website Builder, type the purchased domain into the Purchased Domain entry, and save it as a project.
""",
            [Link("GoDaddy", "https://www.godaddy.com/en"), Link("Namecheap", "https://www.namecheap.com/"), Link("Porkbun", "https://porkbun.com/"), Link("Cloudflare Registrar", "https://www.cloudflare.com/products/registrar/")]),
        new("project-folder", "Create Project Folder", """
Bannister creates the local folder where Codex will edit files. Tap the button below to browse to a parent location (e.g. C:\projects) - Bannister creates the subfolder named after your domain there and saves the path on your project.

Note: this requires a project to be currently loaded in Bannister. If you haven't saved a project yet, go to Website Builder first (save an idea, type a purchased domain, save as project), then come back.
""",
            [new("Create Project Folder", WebsiteSetupActionKind.CreateProjectFolder), new("Open Folder", WebsiteSetupActionKind.OpenProjectFolder)]),
        new("tech-stack", "Initialize Tech Stack", """
Open a terminal in your new project folder (the one Bannister created in the previous step). You can do this via the Bannister Open Folder button to navigate Explorer to it, then Shift+Right-click inside the folder and pick 'Open in Terminal'.

Initialize a Next.js project (recommended starting stack):

    npx create-next-app@latest .

The dot tells it to use the current folder. Answer the prompts with defaults - it'll ask about TypeScript, ESLint, Tailwind CSS, App Router, etc.

Once setup finishes, test it works:

    npm run dev

Open http://localhost:3000 in your browser. You should see the Next.js welcome page.

Alternative stacks if you prefer:
- Astro - better for content-heavy sites
- Vite + React - lighter than Next.js
- Plain HTML/CSS/JS - simplest, no framework
""",
            [Link("Next.js Documentation", "https://nextjs.org/docs"), Link("Astro Documentation", "https://docs.astro.build/"), Link("Vite Documentation", "https://vitejs.dev/")]),
        new("hosting", "Sign Up for Hosting", """
Hosting is where your website actually runs. For most modern websites, Vercel is the recommended choice - designed specifically for Next.js (which Codex works well with) and a generous free tier.

Sign up with your GitHub account so deployment is automatic later.

Alternative hosts:
- Netlify - similar to Vercel, also great free tier
- Cloudflare Pages - cheapest at scale, slightly more setup
- GitHub Pages - free, but only for static sites

For your first project, Vercel is the easiest path.
""",
            [Link("Vercel", "https://vercel.com/signup"), Link("Netlify", "https://www.netlify.com/"), Link("Cloudflare Pages", "https://pages.cloudflare.com/"), Link("GitHub Pages", "https://pages.github.com/")]),
        new("github-push", "Push Your Code to GitHub", """
Open a terminal in your project folder. Initialize Git and commit your code:

    git init
    git add .
    git commit -m "initial commit"

Then create a new EMPTY repository on github.com - do NOT initialize it with a README or .gitignore (you already have local files). GitHub will show you commands like:

    git remote add origin https://github.com/USERNAME/REPO.git
    git branch -M main
    git push -u origin main

Run those in your terminal (use your actual username and repository name). Your code is now on GitHub.
""",
            [Link("Create New Repo", "https://github.com/new")]),
        new("vercel-deploy", "Deploy to Vercel", """
In Vercel, click Add New - Project - import your GitHub repository. Vercel auto-detects Next.js and deploys with default settings.

Vercel gives you a URL like my-site-abc123.vercel.app within a minute or two. Your site is live.

From here, every time you push code to GitHub (git push), Vercel auto-rebuilds and redeploys within 2 minutes. No more manual deploy steps.
""",
            [Link("Vercel Dashboard", "https://vercel.com/dashboard")]),
        new("database", "Provision a Database", """
If your site needs server-side persistence (health monitoring, caching, analytics, user data), add a database from your hosting provider's storage options.

For Vercel with KV (key-value) storage:
1. Go to your Vercel project dashboard
2. Click Storage tab → Create Database
3. Select 'Upstash for Redis' (NOT plain 'Redis' — the plain option uses a different connection format)
4. Pick the Free tier to start
5. Connect it to your project across Production, Preview, and Development environments
6. Vercel auto-injects KV_REST_API_URL and KV_REST_API_TOKEN environment variables
7. Redeploy for the env vars to take effect

IMPORTANT: If your code writes to KV storage but these env vars are missing, writes silently fall back to per-container memory which is lost between serverless requests. Your data will appear to save but will be gone on the next page load.

Alternative databases:
- Vercel Postgres (via Neon) — relational data, SQL queries
- PlanetScale — MySQL-compatible, generous free tier
- Supabase — Postgres + auth + realtime, good free tier
- Turso — edge SQLite, very fast reads

For most small projects starting with KV monitoring and caching, Upstash for Redis on Vercel is the simplest path.

CONSTRAINT FOR YOUR WORKFLOW: Never use Vercel cron schedules with intervals shorter than once per day. The Hobby plan silently rejects deployments that violate this limit — no error, no log, the deploy just never appears. Use on-request self-sampling patterns instead (e.g. sample health data on every status page visit).
""",
            [Link("Vercel Storage Docs", "https://vercel.com/docs/storage"), Link("Upstash", "https://upstash.com/"), Link("Supabase", "https://supabase.com/"), Link("PlanetScale", "https://planetscale.com/")]),
        new("connect-domain", "Connect Your Domain", """
In your Vercel project: Settings - Domains - type your domain and click Add. Vercel shows you DNS records to add at your domain registrar (e.g. GoDaddy).

Log into your registrar's DNS settings and add the records exactly as Vercel shows. Delete any conflicting default records (parking pages, etc.). Save.

DNS propagation takes 5 minutes to 48 hours. Once it completes, Vercel auto-issues an SSL certificate and your domain points to your site.
""",
            [Link("Vercel Domains Docs", "https://vercel.com/docs/projects/domains")])
    ];
}
