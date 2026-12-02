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
| GET | /health | health check |
