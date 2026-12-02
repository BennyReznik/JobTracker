# Job Search Tracker

Keep track of the jobs you apply to: status, next steps, notes, and how long the commute is.
A small C# (.NET 10) program with an Angular web page and a local SQLite database.
Everything stays on your computer.

## Download and run (no install needed)

1. Download the file for your computer from the [Releases page](../../releases):
   - Windows: `JobTracker-win-x64.zip`
   - Mac with Apple chip (M1 or later): `JobTracker-osx-arm64.tar.gz`
   - Mac with Intel chip: `JobTracker-osx-x64.tar.gz`
   - Linux: `JobTracker-linux-x64.tar.gz`
2. Unzip it into any folder (for example Documents).
3. Run `JobTracker` (`JobTracker.exe` on Windows). A window opens, and the tracker opens in your browser at http://localhost:5100.
4. To stop it, close that window (or press Ctrl+C in it).

You don't need .NET, Node or Docker; everything is inside the download.

**First run warnings.** The program is not signed, so your computer may warn you:
- **Windows:** if SmartScreen says "Windows protected your PC", click **More info**, then **Run anyway**.
- **macOS:** if it says the app "can't be opened", right-click (or Control-click) `JobTracker`, choose **Open**, then **Open** again. Or run this once in Terminal, in the unzipped folder: `xattr -dr com.apple.quarantine .`
- **Linux:** if it won't start, run `chmod +x JobTracker` in the folder first.

**Another port.** If port 5100 is busy, start it with another one, for example
`JobTracker --urls http://localhost:5200`.
To stop it from opening the browser, start it with `--OpenBrowser=false`.

## Use AI to fill in jobs (optional)

Click **🔌 Connect AI** and choose how you want to work:

- **Built-in chat:** a chat panel inside the tracker. Needs a Claude API key (details below).
- **Your own AI app:** Claude Code, Claude Desktop, Cursor, VS Code (Copilot), Codex, Gemini CLI or any other app that supports MCP. It uses your existing subscription; no API key is needed. The screen shows the exact command or settings for the app you pick, with a Copy button.

### Connecting your own AI app (MCP)

The tracker includes an MCP connector, so any MCP-capable AI app can read and update your jobs:

| How | Address or command | For |
|---|---|---|
| HTTP, while the tracker runs | `http://localhost:5100/mcp` | Claude Code, Cursor, VS Code, Gemini CLI |
| A command the AI app starts itself | `JobTracker mcp` (full path to the program) | Claude Desktop, Codex |

For example, in Claude Code run `claude mcp add --transport http --scope user job-tracker http://localhost:5100/mcp`.
Then paste a job link or description in your AI app's chat and ask it to add the job to Job Tracker, or tell it news like "Acme rejected me". In Claude Code and Claude Desktop you can also use the ready-made prompts **add-job** and **job-update**.

The connector gives the AI these tools: `get_profile` (today's date and your "about you" text), `list_jobs`, `get_job`, `add_job` and `update_job`. It also sends instructions on how to fill each field, so every AI app fills jobs the same way. There's no delete tool. Most AI apps ask before each change.

If you run the tracker with Docker, AI apps that start a command use `npx -y mcp-remote http://localhost:5100/mcp` instead (needs Node.js), and the tracker must be running.

## Built-in AI assistant

Click **✨ Assistant** to open a chat panel. Paste a job link or the full job description, and the assistant reads it, checks whether the job is already in your tracker, and fills in a job card: company, role, location, notes and, if you've said where you live, commute estimates. You review the card and click **Save**, or **Edit first** to change it in the normal job dialog. Nothing is saved until you click. You can also tell it about updates, like "I applied to Acme today" or "Acme rejected me", and it proposes the change for you to apply.

- **It needs your own Claude API key.** Create one at [console.anthropic.com](https://console.anthropic.com/settings/keys) and paste it in the assistant's ⚙ settings (or set the `ANTHROPIC_API_KEY` environment variable). API use is billed by Anthropic per use, separately from a Claude Pro or Max subscription. Each reply shows how many tokens it used.
- **Model:** Claude Opus 5.5 by default. Sonnet 5.5 and Haiku 5.5 are cheaper options in the settings.
- **About you:** optional text such as where you live and what you're looking for. The assistant uses it for commute estimates and a short "fit" note.
- **Privacy:** the key and the "about you" text are stored only on your computer, in `data/ai-settings.json`. Messages, pasted postings and the job details the assistant looks up are sent to Anthropic's API to get answers.
- **Limitations:** LinkedIn and other pages that need a login can't be read; paste the text instead. Conversations are kept in memory only and are cleared when the app restarts.
- The app accepts requests only from its own page on this computer, so other websites can't use your key.

## Where your data lives

Everything is stored in one file: `data/jobs.db`, in the `data` folder next to the program.
It's created on first run. While the program runs you may also see `jobs.db-wal` and `jobs.db-shm`; they're part of the database, so keep the three files together.

- **Backup:** stop the program, then copy the `data` folder somewhere safe.
- **Restore:** stop the program, put the backed-up `jobs.db` into `data/`, start it again.
- **Upgrade to a new version:** unzip the new version, then copy your old `data` folder next to the new program.
- **Keep the data elsewhere:** start with `--DataDirectory=<folder>` (or set the `DataDirectory` environment variable).
- **Delete all data:** stop the program and delete the `data` folder.

The database tables are created automatically on first start.

## Run with Docker (optional)

If you prefer Docker (Docker Desktop includes Compose):

```bash
docker compose up --build -d
```

Open http://localhost:5100. The database is `data/jobs.db` in this folder. Docker mounts that folder into the container, so deleting containers or images doesn't touch your data.
To stop it, run `docker compose down`. Your data is kept.

## Build the downloads yourself

- **Releases on GitHub:** push a version tag (`git tag v1.0.0`, then `git push origin v1.0.0`). The workflow in `.github/workflows/release.yml` builds Windows, Mac and Linux packages and attaches them to a GitHub Release.
- **Locally:** with only Docker installed, run `./build-release.ps1` (PowerShell). It writes `release/JobTracker-win-x64.zip` and `release/JobTracker-linux-x64.zip`. Mac packages must be built on a Mac, so use the workflow for those.

## Local development

Needs the .NET 10 SDK and Node 24.

```bash
cd backend/JobTracker.Api && dotnet run     # API on http://localhost:5100, data in data/ at the repo root
cd frontend && npm ci && npm start          # http://localhost:4200, sends /api calls to localhost:5100
```

## API

| Method | Path | |
|---|---|---|
| GET/POST | /api/jobs | list / create |
| GET/PUT/DELETE | /api/jobs/{id} | read / update / delete |
| GET/PUT | /api/settings | leaving-time window (HH:mm) |
| GET/PUT | /api/ai/settings | assistant settings (the key is never returned) |
| POST | /api/chat | send a message to the assistant; returns its reply and proposed jobs |
| DELETE | /api/chat/{id} | forget a conversation |
| GET | /health | health check |
| POST | /mcp | MCP connector for AI apps (Streamable HTTP) |
