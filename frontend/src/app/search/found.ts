import { Component, OnInit, inject, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { FoundJob, SearchService, SearchSettings, WatchedCompany, problemText } from './search.service';

export type FoundTab = 'jobs' | 'companies' | 'search';

/** Quick reasons to skip a job; the user can also type their own. */
export const SKIP_REASONS = ['Location', 'Too many office days', 'Not my kind of role', 'Seniority', 'Salary'];

/**
 * "Found": jobs Job Tracker found on the job boards of the companies you watch. Add one to your list (as Wishlist),
 * skip it with a reason (saved as Skipped, so it isn't suggested again), or have your AI check the fit in the chat.
 * Also where you choose the companies to watch and what to look for.
 */
@Component({
  selector: 'app-found',
  imports: [FormsModule],
  templateUrl: './found.html',
  styleUrl: './found.css',
})
export class Found implements OnInit {
  private readonly api = inject(SearchService);

  readonly close = output<void>();
  /** A job was added or skipped: the page reloads its list. */
  readonly jobsChanged = output<void>();
  /** How many found jobs wait, for the header button. */
  readonly countChanged = output<number>();
  /** "Check fit": the text to put in the chat. */
  readonly checkFit = output<string>();

  readonly skipReasons = SKIP_REASONS;
  readonly tab = signal<FoundTab>('jobs');
  readonly jobs = signal<FoundJob[]>([]);
  readonly companies = signal<WatchedCompany[]>([]);
  readonly loading = signal(true);
  readonly error = signal<string | null>(null);
  /** A short line after an action, e.g. "Watching Acme: 3 new jobs". */
  readonly note = signal<string | null>(null);

  /** The job whose skip reason is being asked, and the reason so far. */
  readonly skipping = signal<string | null>(null);
  skipReason = '';
  /** The found job an action is running for. */
  readonly busyJob = signal<string | null>(null);

  companyInput = '';
  readonly adding = signal(false);
  readonly checking = signal(false);

  settings: SearchSettings = { keywords: '', locations: '', exclude: '', checkEveryHours: 6 };
  readonly settingsState = signal<'idle' | 'saving' | 'saved'>('idle');

  async ngOnInit(): Promise<void> {
    try {
      const [jobs, companies, settings] = await Promise.all([this.api.found(), this.api.companies(), this.api.getSettings()]);
      this.jobs.set(jobs);
      this.companies.set(companies);
      this.settings = settings;
      // Nothing watched yet: start where the first company is added.
      if (companies.length === 0) this.tab.set('companies');
      this.countChanged.emit(jobs.length);
    } catch {
      this.error.set("Couldn't load the found jobs.");
    } finally {
      this.loading.set(false);
    }
  }

  /** Switches tab; an error from the other tab doesn't belong here. */
  show(tab: FoundTab): void {
    this.tab.set(tab);
    this.error.set(null);
  }

  // ---- found jobs ----

  async add(job: FoundJob): Promise<void> {
    await this.act(job, () => this.api.add(job.id), `Added ${job.company} – ${job.role} to your list as Wishlist.`);
  }

  startSkip(job: FoundJob): void {
    this.skipping.set(job.id);
    this.skipReason = '';
  }

  cancelSkip(): void {
    this.skipping.set(null);
  }

  async skip(job: FoundJob, reason = this.skipReason): Promise<void> {
    const why = reason.trim();
    if (!why) return;
    await this.act(job, () => this.api.skip(job.id, why), `Skipped ${job.company} – ${job.role}: ${why}.`);
    this.skipping.set(null);
  }

  /** Hands the job to the chat, where the user's AI checks it against the resume. */
  askFit(job: FoundJob): void {
    this.checkFit.emit(
      `Check the fit of this job from my Found list and tell me if I should apply: ${job.company} – ${job.role}, ${job.url}`,
    );
  }

  private async act(job: FoundJob, action: () => Promise<unknown>, done: string): Promise<void> {
    this.busyJob.set(job.id);
    this.error.set(null);
    try {
      await action();
      this.jobs.update((list) => list.filter((j) => j.id !== job.id));
      this.note.set(done);
      this.countChanged.emit(this.jobs().length);
      this.jobsChanged.emit();
    } catch (e) {
      this.error.set(problemText(e, "That didn't work. Try again."));
    } finally {
      this.busyJob.set(null);
    }
  }

  // ---- watched companies ----

  async watch(): Promise<void> {
    const input = this.companyInput.trim();
    if (!input) return;
    this.adding.set(true);
    this.error.set(null);
    this.note.set(null);
    try {
      const { company, newJobs } = await this.api.watch(input);
      this.companyInput = '';
      this.companies.update((list) => [...list, company].sort((a, b) => a.name.localeCompare(b.name)));
      this.note.set(
        `Watching ${company.name} on ${company.boardLabel}: ${company.lastJobCount ?? 0} open jobs, ` +
          `${newJobs} matching your search ${newJobs === 1 ? 'is' : 'are'} in New jobs.`,
      );
      await this.reloadJobs();
    } catch (e) {
      this.error.set(problemText(e, "Couldn't watch that company. Check the link and try again."));
    } finally {
      this.adding.set(false);
    }
  }

  async unwatch(company: WatchedCompany): Promise<void> {
    if (!confirm(`Stop watching ${company.name}? Its jobs waiting in New jobs are removed; jobs you added or skipped stay in your list.`)) return;
    try {
      await this.api.unwatch(company.id);
      this.companies.update((list) => list.filter((c) => c.id !== company.id));
      await this.reloadJobs();
    } catch (e) {
      this.error.set(problemText(e, "Couldn't stop watching it. Try again."));
    }
  }

  /** Reads every watched board now. */
  async checkNow(): Promise<void> {
    this.checking.set(true);
    this.error.set(null);
    this.note.set(null);
    try {
      const r = await this.api.check();
      this.companies.set(await this.api.companies());
      await this.reloadJobs();
      this.note.set(
        `Checked ${r.companies} ${r.companies === 1 ? 'company' : 'companies'}: ${r.newJobs} new ${r.newJobs === 1 ? 'job' : 'jobs'}` +
          (r.failed ? `, ${r.failed} couldn't be read (see Watched companies).` : '.'),
      );
    } catch (e) {
      this.error.set(problemText(e, "Couldn't check the job boards. Try again."));
    } finally {
      this.checking.set(false);
    }
  }

  // ---- what to look for ----

  /** Saves the search and checks the boards again, so New jobs follows it. */
  async saveSettings(): Promise<void> {
    this.settingsState.set('saving');
    this.error.set(null);
    try {
      this.settings = await this.api.saveSettings(this.settings);
      if (this.companies().length) await this.checkNow();
      this.settingsState.set('saved');
      setTimeout(() => this.settingsState.set('idle'), 1500);
    } catch (e) {
      this.settingsState.set('idle');
      this.error.set(problemText(e, "Couldn't save the search. Try again."));
    }
  }

  private async reloadJobs(): Promise<void> {
    this.jobs.set(await this.api.found());
    this.countChanged.emit(this.jobs().length);
  }

  /** "2026-12-01T…" -> "2026-12-01". */
  day(utc: string | null): string {
    return utc ? utc.slice(0, 10) : '';
  }
}
