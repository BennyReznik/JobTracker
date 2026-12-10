import { Component, inject, input, output, signal } from '@angular/core';
import { Update } from '../jobs/job.model';
import { UpdateService, UpdateStatus, errorText } from './update.service';

const pause = (ms: number) => new Promise<void>((done) => setTimeout(done, ms));

/**
 * A newer release on GitHub (the downloaded program asks once per start). "Later" hides it until the next release.
 * "Update now" has the program download, check and unpack it (see Hosting/Updater.cs); the new version then starts
 * in this one's place, and this page reloads into it. Without that, the link downloads the file to install by hand.
 */
@Component({
  selector: 'app-update-bar',
  templateUrl: './update-bar.html',
  styleUrl: './update-bar.css',
})
export class UpdateBar {
  private readonly api = inject(UpdateService);

  readonly update = input.required<Update>();
  readonly later = output<void>();
  readonly openSettings = output<void>();
  /** True from "Update now" until it failed: the old version stops on the way, which isn't "Job Tracker has stopped". */
  readonly updating = output<boolean>();

  /** What it says while updating, or after it failed (null: the usual text). */
  readonly message = signal<string | null>(null);
  readonly busy = signal(false);
  readonly failed = signal(false);

  /** Milliseconds between status checks, and how long to wait for the new version; shorter in the tests. */
  pollMs = 500;
  waitForNewMs = 90_000;

  private step(s: UpdateStatus): string | null {
    switch (s.state) {
      case 'downloading': return `Downloading Job Tracker ${this.update().version}… ${s.percent}%`;
      case 'checking': return 'Checking the download…';
      case 'unzipping': return 'Unpacking…';
      default: return null;
    }
  }

  private fail(message: string): void {
    this.message.set(message);
    this.failed.set(true);
    this.busy.set(false);
    this.updating.emit(false);
  }

  async updateNow(): Promise<void> {
    const version = this.update().version;
    this.busy.set(true);
    this.failed.set(false);
    this.updating.emit(true);
    try {
      await this.api.install();
    } catch (e) {
      return this.fail(errorText(e));
    }
    this.message.set(`Downloading Job Tracker ${version}… 0%`);
    let folder = '';
    for (;;) {
      await pause(this.pollMs);
      const s = await this.api.status();
      if (!s) break; // this version already stopped
      if (s.state === 'failed') return this.fail(s.error ?? 'The update failed.');
      if (s.state === 'starting') {
        folder = s.folder ?? '';
        break;
      }
      const text = this.step(s);
      if (text) this.message.set(text);
    }
    // The new version starts on this address once this one has stopped; then this page reloads into it.
    // A new program's first start can wait for the antivirus to check it (about half a minute on Windows).
    this.message.set(
      `Starting Job Tracker ${version}… The first start can take up to a minute while your computer checks the new ` +
        'program. This page reloads by itself.',
    );
    for (const until = Date.now() + this.waitForNewMs; Date.now() < until; ) {
      await pause(this.pollMs * 2);
      if ((await this.api.runningVersion()) === version) return this.reload();
    }
    this.message.set(
      `Job Tracker ${version} didn't start by itself. Start it from ${folder || 'the folder it was unpacked in'}: ` +
        'your jobs, profile and resume are there.',
    );
  }

  /** Loads the page again from the new version (replaced in the tests). */
  reload(): void {
    location.reload();
  }
}
