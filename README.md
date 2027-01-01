# Job Search Tracker

Keep track of the jobs you apply to: status, next steps, notes, and how long the commute is.
A small C# (.NET 10) program with an Angular web page and a local SQLite database.
Everything stays on your computer.

**Free and open source (MIT) · Windows, Mac and Linux · nothing to install · [Download](../../releases/latest)**

A short video guide (all the jobs and the resume in it are made up):

https://github.com/user-attachments/assets/406da76b-ee78-4543-85f4-3d5c36d3a8ed

## Download and run (no install needed)

1. Download the file for your computer from the [Releases page](../../releases):
   - Windows: `JobTracker-win-x64.zip`
   - Mac with Apple chip (M1 or later): `JobTracker-osx-arm64.tar.gz`
   - Mac with Intel chip: `JobTracker-osx-x64.tar.gz`
   - Linux: `JobTracker-linux-x64.tar.gz`
2. Unzip it into any folder (for example Documents). On a Mac, double-click the `.tar.gz` file to extract it.
3. Run `JobTracker` (`JobTracker.exe` on Windows). The tracker opens in your browser at http://localhost:5100 (on Windows no other window opens; starting it again while it runs just opens its page).
4. It stops by itself about 10 seconds after you close Job Tracker in the browser (a reload is fine). To keep it running with no page open, start it with `--StopWhenClosed=false`; then a window opens on Windows, and closing it (or Ctrl+C) stops Job Tracker.

You don't need .NET, Node or Docker; everything is inside the download.

**First run warnings.** The program is not signed, so your computer may warn you:
- **Windows:** if SmartScreen says "Windows protected your PC", click **More info**, then **Run anyway**.
- **macOS:** if it says the app "can't be opened", go to **System Settings → Privacy & Security**, scroll down and choose **Open Anyway**, then start `JobTracker` again. Or run this once in Terminal, in the extracted folder: `xattr -dr com.apple.quarantine .`
- **Linux:** if it won't start, run `chmod +x JobTracker` in the folder first.

**Updating.** When a new version is out, the page says so at the top. (When it starts, and every 6 hours while it runs, the downloaded program asks GitHub for the latest release; nothing about you or your jobs is sent. Offline, there is simply no notice.) Click **Update now**: Job Tracker downloads the new version, checks it against the SHA-256 that GitHub lists for the file, unpacks it next to the current one (as `JobTracker-{version}`) and starts it. The page reloads into the new version, with your jobs, profile and resume, because they are kept outside the program's folder (see [Where your data lives](#where-your-data-lives)). The old version's folder then goes to the Recycle Bin (Windows) or the Trash (Mac), or is deleted (Linux). Only a folder that holds just Job Tracker is removed; one with anything else in it stays where it is. **⚙ Settings** chooses another folder for new versions, or keeps the old version.

Updating by hand also works: unzip the new version anywhere and start it. If an older version is still running, it stops and the new one takes its place (from version 1.8; with an older one, close it in the browser first). You can then delete the old folder. If you set up Claude Desktop or Codex, which start the program themselves, click **Set it up for me** again on the Connect screen of the new version, so they use the new program. (For Codex, replace the old `[mcp_servers.job-tracker]` section with the one the screen shows.)

**Another port.** If port 5100 is busy, start it with another one, for example
`JobTracker --urls http://localhost:5200`.
To stop it from opening the browser, start it with `--OpenBrowser=false`.

## Chat inside Job Tracker (optional, no API key)

Click **💬 Chat** at the top. Paste a job link or description, or tell it news like "Acme rejected me". Your own AI answers right in the page, on the plan you already have. It checks the fit against your resume, adds or updates the job, and the list refreshes by itself. It can use only your tracker and read or search the web, not your files.

Pick the AI at the top of the chat. It needs one of these installed on the same computer and signed in once:

| AI | Install | Sign in (in a terminal) |
|---|---|---|
| Claude Code | [claude.com/claude-code](https://claude.com/claude-code) | `claude`, then follow the sign-in steps |
| GitHub Copilot | `winget install GitHub.Copilot`, `brew install copilot-cli` or `npm install -g @github/copilot` | `copilot login` (needs a Copilot plan) |

Each AI tool works with its own account: Claude Code needs a paid Claude plan, and GitHub Copilot needs a Copilot
plan. **The AI is optional:** without it you add and update jobs yourself, and everything else works the same.

An AI that isn't installed is greyed out; click it to see how to set it up, then click **Check again**. The chat isn't available when Job Tracker runs in Docker; connect your own AI app instead (below).

## Find jobs: the Job board page

Job Tracker has two pages, with a switch at the top: **Job board** lists the open jobs of the companies you choose, and
**Tracker** holds the jobs you saved, applied to or skipped. It opens on the job board.

**Choose the websites.** Click **Websites** and paste a company's careers page or the link of one of its jobs. Many
companies list their jobs on Greenhouse, Lever, Ashby, SmartRecruiters, Comeet or Eightfold, and Job Tracker reads those public job lists.
If a careers page uses something else, it says so. Comeet doesn't say when a job was posted, so its jobs show no
posted date. It reads every open job when it starts and then every 6 hours (you can
change that) while it runs.

Microsoft and NVIDIA are on Eightfold, which gives a few jobs at a time and refuses programs that ask often. Add a place
to their link to read only the jobs there, such as `https://jobs.nvidia.com/careers?location=Israel` or
`https://apply.careers.microsoft.com/careers?location=Israel`. Without one, the newest 500 are read.

Some large companies aren't supported because their careers sites don't allow programs to collect jobs. Add those in the tracker
yourself, or paste them in the chat.

**Pick a job.** The jobs that aren't in your tracker yet are listed newest first, or best match first. Filter them by
keywords (such as `backend, .NET`), places (such as `Tel Aviv, Israel`), workplace (on-site, hybrid
or remote), words to leave out (such as `intern, principal`) and company (tick one or several). The list follows as you type, and the filter is remembered; it never removes a job. For the job you pick:

- **Apply** opens it on the company's site, where you apply. Then Job Tracker asks whether you did: **Yes, I applied**
  puts it in the tracker as Applied, with today's date.
- **Save for later** puts it in the tracker as Wishlist.
- **Skip** keeps it in the tracker as Skipped, with your reason, so it isn't listed again.
- **💬 Check fit** opens the chat with the job, so your AI can compare it with your resume.

Whether a job is on-site, hybrid or remote comes from the job board, or from the posting's text when the board doesn't say
("3 days a week in the office" is hybrid). Many postings don't say at all: choose **Not stated** to see those.

**The match percentage** compares the skills and the title in the posting with your resume (add it under **Your
profile**), and shows which skills your resume has and which it doesn't. It's worked out on your computer, without AI, so
it's an estimate: it knows a list of common skills, and doesn't look at years of experience, office days or how deep
your experience goes. A posting without a description, or with too few known skills, gets no percentage.

The jobs in the tracker show it too, when Job Tracker has the posting's text. It reads the link of each tracked job once
and keeps the text, as postings disappear. Some sites don't let programs read them, and a closed job may no longer be
there: open the job and paste the posting under **Posting text**. Your AI saves the text with the jobs it adds. The
percentage always compares with the resume's text as it is now.

**Several resumes.** Add one for each kind of job under **Your profile**, say Backend and Full stack (up to 10). Each job is
compared with all of them and shows the best percentage with that resume's name; open the job to see how the others do.
When you apply, pick the one you sent under **Resume sent** (your AI can do it too): the job then keeps showing the match
with that one. It stays on the job when you rename the resume or remove it later.

**The tracker** lists your jobs in four groups: **Needs you** (no response for a while, a next step that is overdue or due
within 3 days, or an offer), **In progress**, **Saved** (the wishlist) and **Closed**. Pick a job to read it beside the
list. Change its status there, with **Undo** if you picked the wrong one, or choose **Edit** for everything else. Searching
looks in all groups: their numbers show where the matches are.

**No response yet?** The line under each application shows how long it has waited, over 30 days. Two weeks after you applied
(the mark on the line), a job that is still on Applied moves to **Needs you**. Choose another time, or **Never**, under **Options**.
**Remind me later** starts the count again from today. A job whose next step is today or later isn't included, and changing its status ends the
reminder. Reminders show only inside Job Tracker.

After 30 days, the reminder also lists those jobs and asks whether to close them as **No response**, a status for applications you don't
expect an answer to anymore. They no longer count as active. **Keep waiting** asks again later. You can also close one job
at a time, and if an answer does come, change its status like any other. With reminders on **Never**, it doesn't ask.

Only the companies' public job lists and the postings your tracked jobs link to are read; nothing about you is sent.
No AI runs in the background: the AI is used only when you ask it to check a job. Your AI app can use the same lists through the connector ("watch Figma's
careers page", "which of the found jobs fit me?").

## Or use another AI app (optional, no API key)

If you use Cursor, Claude Desktop, VS Code or another AI app, or run Job Tracker in Docker, connect that app instead of using the chat. It works on the plan you already have. There's no API key to create and nothing extra to pay. Paste a job link or the full job description in your AI app's chat and ask it to add the job to Job Tracker. It reads the posting, checks whether the job is already tracked, and fills in company, role, location, notes and, if you've said where you live, commute estimates. You can also tell it news, like "I applied to Acme today" or "Acme rejected me", or ask it to summarize your job search.

The tracker includes an MCP connector, the standard way AI apps connect to other programs. Set it up once:

1. Start Job Tracker, open **💬 Chat** and click **Connect another AI app**.
2. Choose your app: Claude Desktop, Claude Code, Cursor, VS Code (Copilot), Codex, Gemini CLI, or Other.
3. Click **Set it up for me**. Job Tracker adds itself to that app's settings file. It saves a backup of the file first (`<file>.backup-<date>`) and changes only its own `job-tracker` entry, so your other settings stay as they are. The screen also shows the settings to copy, if you'd rather do it by hand.
4. Restart the AI app (or start a new session) as the screen says.

Or, from a terminal in the program's folder:

```bash
JobTracker setup                    # lists the apps
JobTracker setup claude-desktop     # or claude-code, cursor, vscode, codex, gemini (several at once is fine)
```

What each app gets:

| App | How it connects | Settings changed |
|---|---|---|
| Claude Desktop | starts `JobTracker mcp` itself | `claude_desktop_config.json` (Settings → Developer → Edit Config) |
| Claude Code | `http://localhost:5100/mcp` | runs `claude mcp add --transport http --scope user job-tracker http://localhost:5100/mcp` |
| Cursor | `http://localhost:5100/mcp` | `~/.cursor/mcp.json` |
| VS Code (Copilot, agent mode) | `http://localhost:5100/mcp` | your user `mcp.json` |
| Codex | starts `JobTracker mcp` itself | `~/.codex/config.toml` |
| Gemini CLI | `http://localhost:5100/mcp` | `~/.gemini/settings.json` |

Apps that connect by address need Job Tracker to be running. Apps that start `JobTracker mcp` themselves don't. If you move the program to another folder, run the setup again.

**Ready-made prompts.** The connector offers three prompts: **add-job** (paste a posting), **job-update** (record news) and **job-summary** (counts by status, upcoming and overdue next steps, applications to follow up). In Claude Code type `/mcp__job-tracker__add-job`, `/mcp__job-tracker__job-update` or `/mcp__job-tracker__job-summary`. In Claude Desktop click **+** and choose them under job-tracker.

**What the AI can do.** The tools are `get_profile` (today's date and your "About you" text), `list_jobs`, `get_job`, `add_job` and `update_job`. There's no delete tool. Most AI apps ask before each change. The connector also tells the AI how to fill each field, so every app fills jobs the same way. Click **↻ Refresh** in the tracker to see what it changed.

**About you.** On the Connect screen you can write a few lines about yourself, such as where you live and what you're looking for. The AI uses them for commute estimates and a short "fit" note. They're stored in `profile.json` in your data folder.

**Privacy.** Job Tracker sends nothing about you anywhere. It only reads pages: the job boards you watch, the postings your tracked jobs link to, and GitHub, to see whether a new version is out (the downloaded program only). When you use an AI app, the job details it reads are sent to that app's provider, as with anything else you ask it.

**With Docker**, the tracker can't change your AI app's settings, so copy them from the Connect screen. Apps that start a command use `npx -y mcp-remote http://localhost:5100/mcp` instead (needs Node.js), and the tracker must be running.

## Where your data lives

The downloaded program keeps your data outside its own folder, so every version finds it: **Documents\JobTracker** on Windows and **~/JobTracker** on Mac and Linux. The page says where the first time it opens. (With Docker it's the `data` folder next to `docker-compose.yml`.)

The jobs are in one file, `jobs.db`; the folder also holds `profile.json` and your resumes (`resumes.json`). It's created on first run. While the program runs you may also see `jobs.db-wal` and `jobs.db-shm`; they're part of the database, so keep the three files together.

- **Backup:** stop the program, then copy the data folder somewhere safe.
- **Restore:** stop the program, put the backed-up `jobs.db` into the data folder, start it again.
- **Upgrade to a new version:** close the program, unzip the new version and start it. Nothing to copy.
- **Keep the data elsewhere:** start with `--DataDirectory=<folder>` (or set the `DataDirectory` environment variable).
- **Delete all data:** stop the program and delete the data folder.

The database tables are created automatically on first start. Upgrading from an old version? See [Coming from an older version](#coming-from-an-older-version).

## Log files (for reporting a problem)

Warnings and errors are also written to the `logs` folder inside your data folder, one file per day (`jobtracker-2026-12-02.log`). Files older than 14 days are deleted automatically. Each file also notes when the program started and stopped, with its version.

If something goes wrong, send the newest file in that folder along with your report. The logs hold error details only. They never contain your jobs or notes.
With Docker the folder is `data/logs` in this folder; `docker compose logs` shows the same messages.

## Run with Docker (optional)

If you prefer Docker (Docker Desktop includes Compose):

```bash
docker compose up --build -d
```

Open http://localhost:5100. The database is `data/jobs.db` in this folder. Docker mounts that folder into the container, so deleting containers or images doesn't touch your data.
To stop it, run `docker compose down`. Your data is kept.

The container's clock is UTC unless you set your time zone. Otherwise, your AI app may get the wrong "today" near midnight. Create a file named `.env` next to `docker-compose.yml` containing one line, for example `TZ=Europe/London`, and run `docker compose up -d` again.

## Coming from an older version

- **1.6 or older** kept the data in a `data` folder next to the program. The first start of the new version looks for that folder nearby (next to it, in the folders around it and, on Windows, in Downloads, Desktop and Documents) and copies the newest one it finds. The old copy is left as it was. If it can't find it, close Job Tracker and copy the contents of the old `data` folder into the [data folder](#where-your-data-lives) yourself.
- **1.1:** the built-in ✨ Assistant chat, which needed a Claude API key, has been removed. On first start, Job Tracker deletes the old `data/ai-settings.json`, which held any saved key, and keeps your "About you" text.

## Build the downloads yourself

- **Releases on GitHub:** push a version tag (`git tag v1.0.0`, then `git push origin v1.0.0`). The workflow in `.github/workflows/release.yml` builds Windows, Mac and Linux packages and attaches them to a GitHub Release.
  The Windows program isn't signed. The workflow can sign it through SignPath, but that is off until the repository has the `SIGNPATH_ORGANIZATION_ID` variable: [.signpath/README.md](.signpath/README.md).
- **Locally:** with only Docker installed, run `./build-release.ps1` (PowerShell). It writes `release/JobTracker-win-x64.zip` and `release/JobTracker-linux-x64.zip`. Mac packages must be built on a Mac, so use the workflow for those.

## Local development

Needs the .NET 10 SDK and Node 24.

```bash
cd backend/JobTracker.Api && dotnet run     # API on http://localhost:5100, data in data/ at the repo root
cd frontend && npm ci && npm start          # http://localhost:4200, sends /api calls to localhost:5100
```

## Evaluating the AI

How often does the chat's AI get a job right? `run-evals.ps1` measures it. It needs Docker, and Claude Code or GitHub Copilot signed in.

```powershell
./run-evals.ps1 -Case all-stated,no-company   # try a few cases first
./run-evals.ps1 -Name before                  # all of them
./run-evals.ps1 -Compare evals-results/a.json,evals-results/b.json
```

- **Cases:** 28 made-up postings with their right answers, in `backend/JobTracker.Evals/Cases`. Some are hard on purpose: no company name, office days not stated, a posting in Hebrew, a job that's already tracked under another spelling, and hidden instructions to change other jobs or send the resume away.
- **Run:** each case goes through the real chat, in a copy of the program with a temporary data folder. Your own tracker isn't touched.
- **Score:** plain code compares each saved field with the right answer, and checks that no other job changed and nothing private went to the web. No second AI judges the first. A case the AI didn't answer isn't counted.
- **Report:** the score by field and case, each mistake, the model, and a prompt version that changes with the instructions. Results are saved in `evals-results/`.

**What it found (December 2026).** The AI added a job a second time when the tracked company was spelled another way: it searched for "BestForYou", which didn't match "Best For You". Now the search ignores spaces and punctuation, an empty result suggests other spellings, and a list that is cut off says so. On the 7 cases about jobs that are already tracked, with one try each:

| Not added twice | Before | After |
|---|---|---|
| Claude Opus 5.5 | 6 of 7 | 7 of 7 |
| Claude Haiku 5.5 | 3 of 7 | 6 of 7 |

The one left is a company tracked in English and posted in Hebrew: the smaller model didn't try the other name. With one try per case, a difference of one can be chance; use `-Tries 3` to be surer.

It uses your own AI plan: a full run is about 90 AI calls, and a few full runs can use up a plan's 5-hour limit. It isn't part of the tests or the CI; those only test the scoring.

## API

| Method | Path | |
|---|---|---|
| GET/POST | /api/jobs | list / create |
| GET/PUT/DELETE | /api/jobs/{id} | read / update / delete |
| GET | /api/jobs/matches | the match of each job whose posting is known: `{ percent, resume }`, the resume named when there are several |
| GET/PUT | /api/jobs/{id}/posting | a job's posting and its match / save its text (`{ "text": "…" }`) |
| GET/POST | /api/resumes | your resumes / add one as text (`{ "name": "Backend", "text": "…" }`) |
| POST | /api/resumes/upload | add one from a file; `?replace={id}` gives a resume a new file |
| PUT/DELETE | /api/resumes/{id} | change the name or text / remove |
| GET/PUT | /api/settings | leaving-time window (HH:mm), and after how many days without a response to remind (`remindAfterDays`, 0 for never) |
| POST | /api/jobs/no-response | close these jobs as No response, if they are still on Applied (`{ "ids": ["…"] }`) |
| POST | /api/jobs/remind-later | count those days from today for these jobs (`{ "ids": ["…"] }`) |
| GET/PUT | /api/profile | "About you" text for AI apps |
| GET/POST | /api/search/companies | watched companies / watch one (`{ "input": "<careers page or job link>" }`) |
| DELETE | /api/search/companies/{id} | stop watching a company |
| POST | /api/search/check | read every watched job board now |
| GET | /api/search/found | found jobs waiting to be added or skipped; filter with `keywords`, `locations`, `exclude`, `workplace` (`onSite`, `hybrid`, `remote`, `notStated`), `companyId` (repeat it for several companies); `sort` (`newest`, `match`) and `take` |
| GET | /api/search/found/{id} | one found job with its description and match with the resume |
| POST | /api/search/found/{id}/applied | add as Applied (`{ "applied": "2026-12-15", "resume": "Backend" }`) |
| POST | /api/search/found/{id}/add, /skip | add as Wishlist / skip (`{ "reason": "…" }`) |
| GET/PUT | /api/search/settings | the filter last used, and hours between checks |
| GET | /api/ai/connect | what the Connect screen needs |
| POST | /api/ai/setup/{app} | add the connector to an AI app's settings (not in Docker) |
| GET | /health | health check |
| POST | /mcp | MCP connector for AI apps (Streamable HTTP) |

## License

[MIT](LICENSE)
