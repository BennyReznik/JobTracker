import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { arrival, dueState, duration, filterJobs, groupJobs, groupOf, sortJobs, waitingDays } from './job-display';
import { CLOSED_STATUSES, GROUPS, Job, JobGroup, JobSort, JobStatus, LONG_AGO_DAYS, SORTS, STATUSES, StatusInfo, toInput } from './job.model';
import { JobService } from './job.service';
import { CardMatch, JobPosting, matchLevel } from './match';
import { MatchView } from './match-view';

const GROUP_KEY = 'jobTracker.group';
const SORT_KEY = 'jobTracker.sort';

/** Where the page sends the user in the tracker: to one job, or to a group. */
export interface TrackerTarget {
  jobId?: string;
  group?: JobGroup;
}

/** What the last status change did, and how to take it back. */
interface Change {
  jobId: string;
  label: string;
  before: { status: JobStatus; applied: string | null };
}

function loadSort(): JobSort {
  const saved = localStorage.getItem(SORT_KEY);
  return SORTS.some((s) => s.value === saved) ? (saved as JobSort) : 'updated';
}

function loadGroup(): JobGroup | null {
  return GROUPS.find((g) => g.value === localStorage.getItem(GROUP_KEY))?.value ?? null;
}

/**
 * The Tracker page: the tracked jobs in four groups, and the one picked beside the list. The page (app.ts) keeps the
 * jobs, the reminders and the windows, as the header and the chat use them too.
 */
@Component({
  selector: 'app-tracker',
  imports: [FormsModule, MatchView],
  templateUrl: './tracker.html',
  styleUrls: ['../panes.css', './tracker.css'],
  host: { '[class.one-job]': 'selected() !== null' },
})
export class Tracker {
  private readonly api = inject(JobService);

  readonly jobs = input.required<Job[]>();
  readonly loading = input(false);
  readonly matches = input<Record<string, CardMatch>>({});
  /** How many postings are still being read from their links. */
  readonly reading = input(0);
  /** The jobs to remind about: how many days ago the user applied, by job id. */
  readonly followUp = input<Record<string, number>>({});
  /** The ones applied to so long ago that an answer is unlikely. */
  readonly longAgo = input<Job[]>([]);
  readonly closing = input(false);
  readonly today = input(new Date());
  readonly remindAfter = input(0);
  readonly remindChoices = input<{ days: number; label: string }[]>([]);
  readonly leaveFrom = input('08:00');
  readonly leaveTo = input('09:00');
  readonly target = input<TrackerTarget | null>(null);

  /** A job was saved here, or found changed elsewhere. */
  readonly changed = output<Job>();
  readonly edit = output<Job>();
  readonly remindLater = output<string[]>();
  readonly closeLongAgo = output<void>();
  readonly keepWaiting = output<void>();
  readonly remindAfterChange = output<number>();
  readonly leaveChange = output<{ from: string; to: string }>();

  readonly groups = GROUPS;
  readonly sorts = SORTS;
  readonly statuses = STATUSES;
  readonly closedStatuses = STATUSES.filter((s) => CLOSED_STATUSES.includes(s.value));
  readonly longAgoDays = LONG_AGO_DAYS;
  readonly duration = duration;
  readonly matchLevel = matchLevel;

  // ---- the list ----

  readonly search = signal('');
  readonly sort = signal<JobSort>(loadSort());
  /** In Closed: only this status. */
  readonly closedStatus = signal<JobStatus | ''>('');

  private readonly grouped = computed(() => groupJobs(this.jobs(), this.followUp(), this.today()));
  /** The jobs of each group that match the search, so its number tells where the matches are. */
  readonly found = computed(() => {
    const all = this.grouped();
    const result = {} as Record<JobGroup, Job[]>;
    for (const g of GROUPS) result[g.value] = filterJobs(all[g.value], this.search());
    return result;
  });

  private readonly groupPicked = signal<JobGroup | null>(loadGroup());
  /** Until one is picked: what needs the user, or else what is going on. */
  readonly group = computed<JobGroup>(() => this.groupPicked() ?? (this.grouped().needsYou.length ? 'needsYou' : 'inProgress'));

  readonly visible = computed(() => {
    const status = this.group() === 'closed' ? this.closedStatus() : '';
    const jobs = this.found()[this.group()];
    return sortJobs(status ? jobs.filter((j) => j.status === status) : jobs, this.sort());
  });

  readonly followUpIds = computed(() => Object.keys(this.followUp()));

  // ---- the job picked ----

  private readonly selectedId = signal<string | null>(null);
  readonly selected = computed(() => this.jobs().find((j) => j.id === this.selectedId()) ?? null);
  /** Its posting and match; null while they load. */
  readonly posting = signal<JobPosting | null>(null);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly change = signal<Change | null>(null);

  constructor() {
    effect(() => {
      const target = this.target();
      if (target) untracked(() => this.goTo(target));
    });
    // Once the jobs are here, the group stays, also when its last job leaves it.
    effect(() => {
      const group = this.group();
      if (this.jobs().length && !this.loading()) untracked(() => this.groupPicked.set(group));
    });
    // Side by side there is room for a job, so show the first one; on a narrow screen the list comes first.
    effect(() => {
      const first = this.visible()[0];
      if (!this.selected() && first && this.sideBySide()) untracked(() => this.pick(first.id));
    });
    // Again when the matches were worked out again, as the posting or the resumes may have changed.
    effect(() => {
      this.matches();
      const id = this.selected()?.id;
      if (id) untracked(() => void this.loadPosting(id));
    });
  }

  private sideBySide(): boolean {
    return typeof matchMedia === 'function' && matchMedia('(min-width: 901px)').matches;
  }

  private goTo({ jobId, group }: TrackerTarget): void {
    this.setSearch('');
    const job = this.jobs().find((j) => j.id === jobId);
    if (job) {
      this.setGroup(this.groupOf(job));
      this.pick(job.id);
      setTimeout(() => document.getElementById(`job-${job.id}`)?.scrollIntoView({ block: 'nearest' }));
    } else if (group) {
      this.setGroup(group);
    }
  }

  setGroup(group: JobGroup): void {
    this.groupPicked.set(group);
    localStorage.setItem(GROUP_KEY, group);
    this.closedStatus.set('');
    this.back();
  }

  setClosedStatus(status: JobStatus | ''): void {
    this.closedStatus.set(status);
    this.back();
  }

  setSearch(text: string): void {
    this.search.set(text);
    if (!this.visible().some((j) => j.id === this.selectedId())) this.back();
  }

  setSort(s: JobSort): void {
    this.sort.set(s);
    localStorage.setItem(SORT_KEY, s);
  }

  select(job: Job): void {
    this.pick(job.id);
    // On a narrow screen the job takes the list's place: start at its top, however far down the list was.
    if (typeof matchMedia === 'function' && !this.sideBySide()) window.scrollTo({ top: 0 });
  }

  /** Back to the list on a narrow screen; side by side, the first job of the list is shown. */
  back(): void {
    this.pick(null);
  }

  private pick(id: string | null): void {
    if (id === this.selectedId()) return;
    this.selectedId.set(id);
    this.posting.set(null);
    this.error.set(null);
    this.change.set(null);
  }

  private async loadPosting(id: string): Promise<void> {
    try {
      const posting = await this.api.getPosting(id);
      if (this.selectedId() === id) this.posting.set(posting);
    } catch {
      // The job can be read without it.
    }
  }

  // ---- changing its status ----

  /** Saves the status picked in the drop-down, which goes back to the real one when that fails. */
  async pickStatus(job: Job, list: HTMLSelectElement): Promise<void> {
    list.value = await this.setStatus(job, list.value as JobStatus);
  }

  /** Returns the status the job has afterwards. */
  async setStatus(job: Job, status: JobStatus): Promise<JobStatus> {
    const applied = status === 'applied' && !job.applied ? isoDate(new Date()) : job.applied;
    const saved = await this.save(job, { status, applied });
    if (saved?.status === status) {
      this.change.set({ jobId: job.id, label: this.statusInfo(status).label, before: { status: job.status, applied: job.applied } });
    }
    return saved?.status ?? job.status;
  }

  async undo(change: Change): Promise<void> {
    const job = this.jobs().find((j) => j.id === change.jobId);
    if (job && (await this.save(job, change.before))) this.change.set(null);
  }

  /** The job as it is now on the server: saved, or the newer version that stopped it from being saved. Null when it failed. */
  private async save(job: Job, over: { status: JobStatus; applied: string | null }): Promise<Job | null> {
    if (this.busy()) return null;
    this.busy.set(true);
    this.error.set(null);
    this.change.set(null);
    try {
      const saved = await this.api.update(job.id, { ...toInput(job), ...over }, job.updatedUtc);
      this.changed.emit(saved);
      return saved;
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 409 && e.error?.id) {
        this.changed.emit(e.error as Job);
        this.error.set("This job changed meanwhile, probably by your AI app, so the status wasn't saved. This is the latest version.");
        return e.error as Job;
      }
      this.error.set('Could not save the status. Try again.');
      return null;
    } finally {
      this.busy.set(false);
    }
  }

  // ---- what the page shows ----

  statusInfo(s: JobStatus): StatusInfo {
    return STATUSES.find((x) => x.value === s)!;
  }

  groupOf(job: Job): JobGroup {
    return groupOf(job, this.followUp(), this.today());
  }

  groupLabel(group: JobGroup): string {
    return GROUPS.find((g) => g.value === group)!.label;
  }

  /** How many days a job has waited for a response. */
  waiting(job: Job): number | null {
    return waitingDays(job, this.today());
  }

  days(n: number): string {
    return n <= 0 ? 'Today' : n === 1 ? '1 day' : `${n} days`;
  }

  late(days: number): boolean {
    return this.remindAfter() > 0 && days >= this.remindAfter();
  }

  /** Along the waiting line, in percent. */
  along(days: number): number {
    return Math.min(100, (Math.max(0, days) / LONG_AGO_DAYS) * 100);
  }

  due(job: Job): 'overdue' | 'soon' | null {
    return dueState(job.nextDate, this.today());
  }

  arrival(min: number | null, max: number | null): string | null {
    return arrival(min, max, this.leaveFrom(), this.leaveTo());
  }

  /** A click or the keyboard focus went elsewhere: the open options close. */
  closeOptions(options: HTMLDetailsElement, to: EventTarget | null): void {
    if (options.open && to instanceof Node && !options.contains(to)) options.open = false;
  }
}

/** yyyy-mm-dd, in the user's time zone. */
function isoDate(d: Date): string {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}
