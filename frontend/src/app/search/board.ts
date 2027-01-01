import { Component, DestroyRef, OnInit, inject, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { matchLevel } from '../jobs/match';
import { MatchView } from '../jobs/match-view';
import { Companies } from './companies';
import { FoundFilter, FoundJob, FoundJobDetails, FoundSort, SearchService, WORKPLACES, WatchedCompany, Workplace, problemText, today } from './search.service';

/** How many jobs the list shows at first, and how many "Show more" adds. */
export const PAGE = 100;

/** Quick reasons to skip a job; the user can also type their own. */
export const SKIP_REASONS = ['Location', 'Too many office days', 'Not my kind of role', 'Seniority', 'Salary'];

const SORT_KEY = 'jobTracker.boardSort';
const APPLYING_KEY = 'jobTracker.applying';

/** A job whose application form was opened: the page asks whether the user applied. */
type Applying = Pick<FoundJob, 'id' | 'company' | 'role'>;

function loadApplying(): Applying[] {
  try {
    const saved: unknown = JSON.parse(localStorage.getItem(APPLYING_KEY) ?? '[]');
    return Array.isArray(saved) ? saved : [];
  } catch {
    return [];
  }
}

/**
 * The Job board page: every job on the job boards of the watched companies that isn't in the tracker yet. The list is
 * on the left, with a filter that applies as you type and is remembered; the job picked is on the right, with how well
 * it matches the resume. Applying happens on the company's site; after "Yes, I applied" the job is in the tracker.
 */
@Component({
  selector: 'app-board',
  imports: [FormsModule, Companies, MatchView],
  templateUrl: './board.html',
  styleUrls: ['../panes.css', './board.css'],
})
export class Board implements OnInit {
  private readonly api = inject(SearchService);

  /** A job went into the tracker: the page reloads its list. */
  readonly jobsChanged = output<void>();
  /** How many jobs match the filter, for the page switch. */
  readonly countChanged = output<number>();
  /** "Check fit": the text to put in the chat. */
  readonly checkFit = output<string>();
  /** "Add your resume". */
  readonly openProfile = output<void>();
  /** "See it in the tracker": the tracked job's id. */
  readonly openInTracker = output<string>();

  readonly skipReasons = SKIP_REASONS;
  readonly loading = signal(true);
  readonly error = signal<string | null>(null);
  /** What just happened, with the tracked job it's about. */
  readonly note = signal<{ text: string; jobId?: string } | null>(null);

  // ---- the list ----

  /** The jobs shown: the first that match the filter, up to `take`. */
  readonly jobs = signal<FoundJob[]>([]);
  readonly matching = signal(0);
  readonly total = signal(0);
  readonly notStated = signal(0);
  readonly workplaces = WORKPLACES;
  readonly hasResume = signal(true);
  /** Their names; with several, "Did you apply?" asks which one was sent. */
  readonly resumes = signal<string[]>([]);
  /** The one picked there, by job id. Not filled in, as only the user knows. */
  readonly sentResume: Record<string, string | null> = {};
  private take = PAGE;
  filter: FoundFilter = { keywords: '', locations: '', exclude: '', workplace: '', companyIds: [] };
  readonly sort = signal<FoundSort>(localStorage.getItem(SORT_KEY) === 'match' ? 'match' : 'newest');
  /** Milliseconds after the last key before the filter applies; shorter in the tests. */
  filterDelayMs = 300;
  private filterTimer: ReturnType<typeof setTimeout> | null = null;
  /** Counts the list requests, so a slow old answer doesn't replace a newer one. */
  private request = 0;
  /** The page was left: an answer that still arrives has nowhere to go. */
  private closed = false;

  readonly companies = signal<WatchedCompany[]>([]);
  readonly companiesOpen = signal(false);
  readonly checking = signal(false);
  checkEveryHours = 6;

  // ---- the job picked ----

  readonly selected = signal<FoundJob | null>(null);
  /** The whole description and the match; null while it loads. */
  readonly details = signal<FoundJobDetails | null>(null);
  readonly skipping = signal(false);
  skipReason = '';
  readonly busy = signal(false);
  readonly applying = signal<Applying[]>(loadApplying());

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.closed = true;
      // Left right after typing: the filter is still remembered.
      if (this.filterTimer === null) return;
      clearTimeout(this.filterTimer);
      void this.saveSettings().catch(() => undefined);
    });
  }

  async ngOnInit(): Promise<void> {
    try {
      const [companies, settings] = await Promise.all([this.api.companies(), this.api.getSettings()]);
      this.companies.set(companies);
      this.filter = { keywords: settings.keywords, locations: settings.locations, exclude: settings.exclude, workplace: settings.workplace, companyIds: [] };
      this.checkEveryHours = settings.checkEveryHours;
      await this.loadJobs();
    } catch {
      this.error.set("Couldn't load the jobs. Is Job Tracker running?");
    } finally {
      this.loading.set(false);
    }
  }

  /** Both the list and the job picked again, e.g. after the resume changed. */
  async reload(): Promise<void> {
    await this.reloadList();
    const job = this.selected();
    if (job) await this.select(job);
  }

  private async loadJobs(): Promise<void> {
    const request = ++this.request;
    const [list, count] = await Promise.all([this.api.found(this.filter, this.sort(), this.take), this.api.count()]);
    if (this.closed || request !== this.request) return;
    this.jobs.set(list.jobs);
    this.matching.set(list.matching);
    this.total.set(list.total);
    this.notStated.set(list.notStated);
    this.hasResume.set(list.hasResume);
    this.resumes.set(list.resumes);
    this.countChanged.emit(count);
    const selected = this.selected();
    if (selected && !list.jobs.some((j) => j.id === selected.id)) this.back();
    // Side by side there is room for a job, so show the first one; on a narrow screen the list comes first.
    if (!this.selected() && list.jobs.length && this.sideBySide()) void this.select(list.jobs[0]);
  }

  private async reloadList(): Promise<void> {
    try {
      await this.loadJobs();
    } catch (e) {
      this.error.set(problemText(e, "Couldn't load the jobs. Try again."));
    }
  }

  private sideBySide(): boolean {
    return typeof matchMedia === 'function' && matchMedia('(min-width: 901px)').matches;
  }

  // ---- the filter ----

  /** Typed something: apply and remember it once the typing stops. */
  filterChanged(): void {
    if (this.filterTimer !== null) clearTimeout(this.filterTimer);
    this.filterTimer = setTimeout(() => void this.applyFilter(), this.filterDelayMs);
  }

  async applyFilter(): Promise<void> {
    if (this.filterTimer !== null) clearTimeout(this.filterTimer);
    this.filterTimer = null;
    this.take = PAGE;
    this.error.set(null);
    try {
      await this.saveSettings();
      await this.loadJobs();
    } catch (e) {
      this.error.set(problemText(e, "Couldn't filter the jobs. Try again."));
    }
  }

  hasFilter(): boolean {
    return Object.values(this.filter).some((v) => (typeof v === 'string' ? v.trim() : v).length > 0);
  }

  clearFilter(): Promise<void> {
    this.filter = { keywords: '', locations: '', exclude: '', workplace: '', companyIds: [] };
    return this.applyFilter();
  }

  /** Ticks or unticks a company; none ticked means all. */
  toggleCompany(id: string): Promise<void> {
    const picked = this.filter.companyIds;
    this.filter.companyIds = picked.includes(id) ? picked.filter((c) => c !== id) : [...picked, id];
    return this.applyFilter();
  }

  allCompanies(): Promise<void> {
    this.filter.companyIds = [];
    return this.applyFilter();
  }

  /** What the closed company filter says. */
  companiesPicked(): string {
    const picked = this.companies().filter((c) => this.filter.companyIds.includes(c.id));
    return picked.length === 0 ? 'All' : picked.length === 1 ? picked[0].name : `${picked.length} companies`;
  }

  /** A click or the keyboard focus went elsewhere: the open company list closes. */
  closeCompanyList(list: HTMLDetailsElement, to: EventTarget | null): void {
    if (list.open && to instanceof Node && !list.contains(to)) list.open = false;
  }

  /** "40 more don't say": the jobs whose posting doesn't say where the work is done. */
  showNotStated(): Promise<void> {
    this.filter.workplace = 'notStated';
    return this.applyFilter();
  }

  async setSort(sort: FoundSort): Promise<void> {
    this.sort.set(sort);
    localStorage.setItem(SORT_KEY, sort);
    this.take = PAGE;
    await this.reloadList();
  }

  async showMore(): Promise<void> {
    this.take += PAGE;
    await this.reloadList();
  }

  private async saveSettings(): Promise<void> {
    const { keywords, locations, exclude, workplace } = this.filter;
    await this.api.saveSettings({ keywords, locations, exclude, workplace, checkEveryHours: this.checkEveryHours });
  }

  // ---- one job ----

  async select(job: FoundJob): Promise<void> {
    if (this.selected()?.id !== job.id) {
      this.details.set(null);
      this.skipping.set(false);
      this.error.set(null);
      // On a narrow screen the job takes the list's place: start at its top, however far down the list was.
      if (typeof matchMedia === 'function' && !this.sideBySide()) window.scrollTo({ top: 0 });
    }
    this.selected.set(job);
    try {
      const details = await this.api.details(job.id);
      if (this.selected()?.id !== job.id) return;
      this.details.set(details);
      // Opening it can bring the description, and with it the match.
      this.jobs.update((list) => list.map((j) => (j.id === job.id ? details.job : j)));
    } catch (e) {
      if (this.selected()?.id === job.id) this.error.set(problemText(e, "Couldn't open that job. It may have left the job board."));
    }
  }

  /** Back to the list (narrow screens). */
  back(): void {
    this.selected.set(null);
    this.details.set(null);
    this.skipping.set(false);
  }

  /** The job opens on the company's site, where the user applies; the page asks afterwards whether they did. */
  startApply(job: FoundJob): void {
    this.note.set(null);
    const { id, company, role } = job;
    this.setApplying([...this.applying().filter((a) => a.id !== id), { id, company, role }]);
  }

  /** "Not yet": the job stays on the board. */
  notApplied(job: Applying): void {
    this.setApplying(this.applying().filter((a) => a.id !== job.id));
  }

  applied(job: Applying): Promise<void> {
    return this.track(job, () => this.api.applied(job.id, today(), this.sentResume[job.id] ?? null), `${job.company} – ${job.role} is in your tracker as Applied.`);
  }

  save(job: FoundJob): Promise<void> {
    return this.track(job, () => this.api.add(job.id), `${job.company} – ${job.role} is in your tracker as Wishlist.`);
  }

  startSkip(): void {
    this.skipping.set(true);
    this.skipReason = '';
  }

  async skip(job: FoundJob, reason = this.skipReason): Promise<void> {
    const why = reason.trim();
    if (why) await this.track(job, () => this.api.skip(job.id, why), `Skipped ${job.company} – ${job.role}: ${why}.`);
  }

  /** Hands the job to the chat, where the user's AI checks it against the resume. */
  askFit(job: FoundJob): void {
    this.checkFit.emit(
      `Check the fit of this job from my Found list and tell me if I should apply: ${job.company} – ${job.role}, ${job.url}`,
    );
  }

  private setApplying(list: Applying[]): void {
    this.applying.set(list);
    localStorage.setItem(APPLYING_KEY, JSON.stringify(list));
  }

  /** Moves a job into the tracker; the next one in the list takes its place. */
  private async track(job: Applying, action: () => Promise<{ id: string }>, done: string): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      const tracked = await action();
      this.notApplied(job);
      if (this.closed) return;
      const list = this.jobs();
      const at = list.findIndex((j) => j.id === job.id);
      const left = list.filter((j) => j.id !== job.id);
      this.jobs.set(left);
      if (at >= 0) this.matching.update((n) => n - 1);
      this.total.update((n) => n - 1);
      this.note.set({ text: done, jobId: tracked.id });
      if (this.selected()?.id === job.id) {
        this.back();
        const next = left[Math.min(at, left.length - 1)];
        if (next && this.sideBySide()) void this.select(next);
      }
      // The page reloads the tracker and the count on the page switch.
      this.jobsChanged.emit();
    } catch (e) {
      this.error.set(problemText(e, "That didn't work. If the job has left the job board, add it in the tracker with + Add job."));
    } finally {
      this.busy.set(false);
    }
  }

  // ---- the websites ----

  /** A company was added or removed. */
  async companiesChanged(companies: WatchedCompany[]): Promise<void> {
    this.companies.set(companies);
    this.filter.companyIds = this.filter.companyIds.filter((id) => companies.some((c) => c.id === id));
    await this.reloadList();
  }

  /** Reads every website now. */
  async checkNow(): Promise<void> {
    this.checking.set(true);
    this.error.set(null);
    try {
      const r = await this.api.check();
      this.companies.set(await this.api.companies());
      await this.loadJobs();
      this.note.set({
        text:
          `Read ${r.companies} ${r.companies === 1 ? 'website' : 'websites'}: ${r.newJobs} new ${r.newJobs === 1 ? 'job' : 'jobs'}` +
          (r.failed ? `, ${r.failed} couldn't be read (see Websites).` : '.'),
      });
    } catch (e) {
      this.error.set(problemText(e, "Couldn't read the websites. Try again."));
    } finally {
      this.checking.set(false);
    }
  }

  // ---- shown ----

  readonly matchLevel = matchLevel;

  workplaceLabel(workplace: Workplace): string {
    return WORKPLACES.find((w) => w.value === workplace)!.label;
  }

  /** "2026-12-01T…" -> "2026-12-01". */
  day(utc: string | null): string {
    return utc ? utc.slice(0, 10) : '';
  }
}
