# Video guide

A short video (about 100 seconds) that shows new users how to get started with Job Tracker.
It is made in code, so it can be rebuilt whenever the app changes:

- **Playwright** (`scripts/record.mjs`) starts a throwaway copy of Job Tracker with made-up jobs and records
  six clips: the job list, adding a job, updating a job, commute times, connecting an AI app with one click,
  and the AI app adding jobs from a pasted link and a pasted description. That last chat is drawn by Remotion as an example;
  the jobs it adds are real, sent through the tracker's AI connector the same way an AI app does.
- **Remotion** (`src/`) adds the intro, the "get started" steps, captions, a browser frame and the end card,
  and renders `out/guide.mp4`.

## Rebuild it

You only need Docker:

```powershell
pwsh docs/video/build-video.ps1
```

The recordings never touch your own tracker: the copy runs inside the container with an empty data folder.

## What to edit

- Captions and scene order: `CAPTIONS` in `src/Guide.tsx`.
- Intro, "get started" and end cards: `Intro`, `GetStarted` and `Outro` in `src/Guide.tsx`.
- What each clip does, and the demo jobs: `scenes` and `demoJobs` in `scripts/record.mjs`.

Remotion is free for individuals and small companies; see https://www.remotion.dev/license.
