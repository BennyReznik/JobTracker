import { Component, DestroyRef, OnInit, computed, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Chat } from './chat/chat';
import { ConnectAi } from './connect-ai/connect-ai';
import { JobDialog } from './jobs/job-dialog';
import { arrival, daysWithoutResponse, dueState, duration, filterJobs, sortJobs } from './jobs/job-display';
import { Job, JobFilter, JobSort, JobStatus, LONG_AGO_DAYS, REMIND_CHOICES, SORTS, STATUSES, StatusInfo, isActive, Update } from './jobs/job.model';
import { JobService } from './jobs/job.service';
import { CardMatch, matchLevel } from './jobs/match';
import { Profile } from './profile/profile';
import { Board } from './search/board';
import { UpdateBar } from './update/update-bar';
import { UpdateSettings } from './update/update-settings';

const FILTER_KEY = 'jobTracker.filter';
const SORT_KEY = 'jobTracker.sort';
const CHAT_HINT_KEY = 'jobTracker.chatHint';
const UPDATE_LATER_KEY = 'jobTracker.updateLater';
/** How often an open page asks for a newer release. */
const UPDATE_CHECK_MS = 30 * 60 * 1000;
/** How soon to ask again for the matches while postings are still being read. */
const MATCHES_AGAIN_MS = 10_000;
const DATA_NOTICE_KEY = 'jobTracker.dataNotice';

/** The two pages, each with its own address (#board, #tracker), so Back and reload work. */
export type Page = 'board' | 'tracker';

/** The page in the address; the app opens on the job board. */
function pageFromAddress(): Page {
  return location.hash === '#tracker' ? 'tracker' : 'board';
}

function loadSort(): JobSort {
  const saved = localStorage.getItem(SORT_KEY);
  return SORTS.some((s) => s.value === saved) ? (saved as JobSort) : 'updated';
}

function loadFilter(): JobFilter {
  const saved = localStorage.getItem(FILTER_KEY);
  const valid = ['all', 'active', 'followUp', ...STATUSES.map((s) => s.value)];
  return saved && valid.includes(saved) ? (saved as JobFilter) : 'all';
}

@Component({
  selector: 'app-root',
  imports: [FormsModule, ConnectAi, Profile, Board, Chat, JobDialog, UpdateBar, UpdateSettings],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App implements OnInit {
  private readonly api = inject(JobService);
  private readonly destroyRef = inject(DestroyRef);

  // ---- the two pages ----

  readonly page = signal<Page>(pageFromAddress());
  private readonly board = viewChild(Board);
  /** The tracked job to point out, after "See it in the tracker". */
  readonly highlighted = signal<string | null>(null);

  constructor() {
    const follow = () => this.page.set(pageFromAddress());
    window.addEventListener('hashchange', follow);
    this.destroyRef.onDestroy(() => window.removeEventListener('hashchange', follow));
    this.destroyRef.onDestroy(() => clearTimeout(this.matchesTimer));
  }

  show(page: Page): void {
    this.highlighted.set(null);
    this.page.set(page);
    location.hash = page;
  }

  /** "See it in the tracker": the whole list, with that job in view. */
  async showInTracker(id: string): Promise<void> {
    this.search.set('');
    this.setFilter('all');
    this.show('tracker');
    this.highlighted.set(id);
    await this.refresh();
    setTimeout(() => document.getElementById(`job-${id}`)?.scrollIntoView({ block: 'center' }));
  }

  /** The resume may have changed, and with it how well the jobs match. */
  profileClosed(): void {
    this.profileOpen.set(false);
    void this.board()?.reload();
    void this.refresh();   // A renamed resume has its new name on the jobs too.
  }

  readonly statuses = STATUSES;
  readonly sorts = SORTS;

  readonly jobs = signal<Job[]>([]);
  readonly filter = signal<JobFilter>(loadFilter());
  readonly sort = signal<JobSort>(loadSort());
  readonly search = signal('');
  readonly leaveFrom = signal('08:00');
  readonly leaveTo = signal('09:00');
  readonly error = signal<string | null>(null);
  readonly loading = signal(true);

  /** The Add job / Edit job window: open, and the job it edits (null for a new one). */
  readonly dialogOpen = signal(false);
  readonly editing = signal<Job | null>(null);

  readonly counts = computed(() => {
    const result: Record<string, number> = { all: this.jobs().length, active: 0 };
    for (const s of STATUSES) result[s.value] = 0;
    for (const j of this.jobs()) {
      result[j.status]++;
      if (isActive(j.status)) result['active']++;
    }
    return result;
  });

  readonly visible = computed(() =>
    sortJobs(filterJobs(this.jobs(), this.filter(), this.search(), this.followUp()), this.sort()),
  );

  // ---- the reminder about jobs without a response ----

  /** Remind after this many days without a response; 0 for never. */
  readonly remindAfter = signal(0);
  /** The list of choices, with the saved one when it isn't among them (it can be set through the API). */
  readonly remindChoices = computed(() => {
    const days = this.remindAfter();
    return REMIND_CHOICES.some((c) => c.days === days) ? REMIND_CHOICES : [...REMIND_CHOICES, { days, label: `${days} days` }];
  });
  /** Moves on while the page stays open for days. */
  private readonly today = signal(new Date());
  /** The jobs to remind about: how many days ago the user applied, by job id. */
  readonly followUp = computed(() => {
    const result: Record<string, number> = {};
    for (const j of this.jobs()) {
      const days = daysWithoutResponse(j, this.remindAfter(), this.today());
      if (days !== null) result[j.id] = days;
    }
    return result;
  });
  readonly followUpCount = computed(() => Object.keys(this.followUp()).length);

  /** The ones applied to so long ago that an answer is unlikely: the page asks whether to close them. */
  readonly longAgo = computed(() => this.jobs().filter((j) => this.followUp()[j.id] >= LONG_AGO_DAYS));
  readonly longAgoDays = LONG_AGO_DAYS;
  readonly longAgoNames = computed(() => this.longAgo().map((j) => `${j.company} (${j.role})`).join(', '));
  readonly closing = signal(false);

  /** "Close as No response", for one job or all the page asks about. */
  async closeNoResponse(ids = this.longAgo().map((j) => j.id)): Promise<void> {
    if (this.closing()) return;
    this.closing.set(true);
    try {
      const now = new Map((await this.api.closeNoResponse(ids)).map((j) => [j.id, j]));
      this.jobs.update((list) => list.map((j) => now.get(j.id) ?? j));
      this.error.set(null);
    } catch {
      this.error.set('Could not close as No response. Try again.');
    } finally {
      this.closing.set(false);
    }
  }

  /** "Keep waiting": asks again after the reminder's number of days. */
  async keepWaiting(): Promise<void> {
    await this.remindLater(this.longAgo().map((j) => j.id));
  }

  /** "Show them": the tracker with only those jobs. */
  showFollowUp(): void {
    this.search.set('');
    this.setFilter('followUp');
    this.show('tracker');
  }

  async setRemindAfter(days: number): Promise<void> {
    const before = this.remindAfter();
    this.remindAfter.set(days);
    if (await this.saveSettings('Could not save when to remind you.')) {
      if (days === 0 && this.filter() === 'followUp') this.setFilter('all');   // its tile is gone
    } else {
      this.remindAfter.set(before);
    }
  }

  /** "Remind me later": starts counting the days again from today, for one job or all that are due. */
  async remindLater(ids = Object.keys(this.followUp())): Promise<void> {
    try {
      const remindFrom = await this.api.remindLater(ids);
      this.jobs.update((list) => list.map((j) => (ids.includes(j.id) ? { ...j, remindFrom } : j)));
      this.error.set(null);
    } catch {
      this.error.set('Could not put off the reminder. Try again.');
    }
  }

  setSort(s: JobSort): void {
    this.sort.set(s);
    localStorage.setItem(SORT_KEY, s);
  }

  /** The connection to the program is lost: it stopped, e.g. its window was closed. */
  readonly stopped = signal(false);

  /**
   * Keeps a connection open while this page is open: the downloaded program stops when the last page closes.
   * If the connection drops, the browser retries by itself, and the notice goes away when it is back.
   */
  private watchPresence(): void {
    if (typeof EventSource === 'undefined') return;
    const presence = new EventSource('/api/presence');
    presence.onopen = () => this.stopped.set(false);
    presence.onerror = () => this.stopped.set(true);
  }

  async ngOnInit(): Promise<void> {
    this.watchPresence();
    try {
      const [jobs, settings] = await Promise.all([this.api.list(), this.api.getSettings()]);
      this.jobs.set(jobs);
      this.leaveFrom.set(settings.leaveFrom);
      this.leaveTo.set(settings.leaveTo);
      this.remindAfter.set(settings.remindAfterDays);
      if (!settings.remindAfterDays && this.filter() === 'followUp') this.setFilter('all');
      void this.loadMatches();
      await this.checkAiStatus();
      void this.checkForUpdate();
      void this.checkFound();
      const timer = setInterval(() => {
        this.today.set(new Date());
        void this.checkForUpdate();
        void this.checkFound();
      }, UPDATE_CHECK_MS);
      this.destroyRef.onDestroy(() => clearInterval(timer));
      void this.checkDataNotice();
    } catch {
      this.error.set('Could not reach the API. Is the backend running?');
    } finally {
      this.loading.set(false);
    }
  }

  statusInfo(s: JobStatus): StatusInfo {
    return STATUSES.find((x) => x.value === s)!;
  }

  setFilter(f: JobFilter): void {
    this.filter.set(f);
    localStorage.setItem(FILTER_KEY, f);
  }

  // ---- shown on each job card (see jobs/job-display.ts) ----

  arrival(min: number | null, max: number | null): string | null {
    return arrival(min, max, this.leaveFrom(), this.leaveTo());
  }

  readonly duration = duration;

  /** How well each job matches the resume that fits it best (or the one sent), by job id; only the jobs whose posting is known. */
  readonly matches = signal<Record<string, CardMatch>>({});
  /** How many postings are still being read from their links. */
  readonly reading = signal(0);
  readonly matchLevel = matchLevel;
  private matchesTimer?: ReturnType<typeof setTimeout>;

  /** Again while postings are being read, so the percentages appear as they come in. */
  async loadMatches(): Promise<void> {
    clearTimeout(this.matchesTimer);
    try {
      const { matches, reading } = await this.api.getMatches();
      this.matches.set(matches);
      this.reading.set(reading);
      clearTimeout(this.matchesTimer);
      if (reading > 0 && !this.destroyRef.destroyed) this.matchesTimer = setTimeout(() => void this.loadMatches(), MATCHES_AGAIN_MS);
    } catch {
      this.reading.set(0);   // The cards stay as they are; Refresh asks again.
    }
  }

  dueState(j: Job): 'overdue' | 'soon' | null {
    return dueState(j.nextDate);
  }

  // ---- settings ----

  async saveLeaveWindow(): Promise<void> {
    await this.saveSettings('Could not save the leaving-time window (use HH:mm).');
  }

  private async saveSettings(failed: string): Promise<boolean> {
    try {
      await this.api.saveSettings({ leaveFrom: this.leaveFrom(), leaveTo: this.leaveTo(), remindAfterDays: this.remindAfter() });
      this.error.set(null);
      return true;
    } catch {
      this.error.set(failed);
      return false;
    }
  }

  // ---- your AI app ----

  readonly connectOpen = signal(false);
  readonly profileOpen = signal(false);
  /** The chat panel, where the user's own AI answers inside the page. Closed at first: the job board needs the room. */
  readonly chatOpen = signal(false);

  /**
   * False until an AI has used the tracker's connector (the chat does too); starts true so the hint doesn't
   * flash on load.
   */
  readonly aiConnected = signal(true);
  /** "Not now" on the hint: hide the bubble, but keep the dot on the Chat button until the AI is used. */
  readonly chatHintDismissed = signal(localStorage.getItem(CHAT_HINT_KEY) === 'dismissed');
  /** First-time hint pointing at the Chat button. */
  readonly showChatHint = computed(
    () =>
      !this.loading() && !this.aiConnected() && !this.chatHintDismissed() &&
      // Not over the job board or an open window.
      this.page() === 'tracker' &&
      !this.connectOpen() && !this.profileOpen() && !this.dialogOpen() && !this.chatOpen(),
  );

  // ---- the job board (see search/board.ts) ----

  /** How many jobs on the board match the filter, on the page switch. */
  readonly foundCount = signal(0);
  /** What "Check fit" puts in the chat's message box. */
  readonly chatPrefill = signal<{ text: string } | null>(null);

  /** Asks how many jobs on the board match: on start, with Refresh, and every 30 minutes (the boards are read every few hours). */
  async checkFound(): Promise<void> {
    try {
      this.foundCount.set(await this.api.getFoundCount());
    } catch {
      // An older backend or no connection: no count.
    }
  }

  /** "Check fit" on a job: the chat opens with the question ready to send. */
  checkFit(text: string): void {
    this.chatPrefill.set({ text });
    this.chatOpen.set(true);
  }

  /** The fallback for people whose AI isn't supported by the chat: connect their own AI app instead. */
  openConnect(): void {
    this.connectOpen.set(true);
  }

  dismissChatHint(): void {
    this.chatHintDismissed.set(true);
    localStorage.setItem(CHAT_HINT_KEY, 'dismissed');
  }

  private async checkAiStatus(): Promise<void> {
    try {
      this.aiConnected.set((await this.api.getAiStatus()).connected);
    } catch {
      // An older or unreachable backend: no hint.
    }
  }

  // ---- a new version ----

  /** A newer release to tell the user about, until they choose "Later" for that version. */
  readonly update = signal<Update | null>(null);
  /** "Update now" is going: this version stops on the way, which isn't "Job Tracker has stopped". */
  readonly updating = signal(false);
  /** The downloaded program: it has Settings (where updates go). */
  readonly standalone = signal(false);
  readonly settingsOpen = signal(false);

  /**
   * Asks the program for a newer release: when the page opens and every 30 minutes while it stays open (the
   * program asks GitHub at most every 6 hours, see Hosting/Updates.cs), so a page left open still hears of one.
   * Not while an update is going, and the bar already shown for a version stays as it is.
   */
  async checkForUpdate(): Promise<void> {
    if (this.updating()) return;
    try {
      const update = await this.api.getUpdate();
      if (!update || localStorage.getItem(UPDATE_LATER_KEY) === update.version) return;
      if (this.update()?.version !== update.version) this.update.set(update);
    } catch {
      // An older backend or no connection: no notice.
    }
  }

  // ---- where the data is (the downloaded program has no window to say so) ----

  /**
   * Said once: where the data is kept, that it was copied from an older copy of Job Tracker, or after an update,
   * what happened to the old version's folder.
   */
  readonly dataNotice = signal<string | null>(null);
  private dataNoticeSeen = '';
  /** Milliseconds between asking whether the old folder is removed yet, right after an update; shorter in the tests. */
  removalPollMs = 1000;

  private async checkDataNotice(): Promise<void> {
    try {
      let info = await this.api.getAppInfo();
      this.standalone.set(info.standalone);
      const dataDirectory = info.dataDirectory;
      if (!dataDirectory) return;
      // Right after an update the new version is still removing the old folder: wait for what happened, up to 30 s.
      for (let i = 0; info.updated && !info.updated.message && i < 30; i++) {
        await new Promise((done) => setTimeout(done, this.removalPollMs));
        info = await this.api.getAppInfo().catch(() => info);
      }
      const seen = info.updated ? `updated:${info.version}` : info.copiedFrom ? `copied:${info.copiedFrom}` : dataDirectory;
      if (localStorage.getItem(DATA_NOTICE_KEY) === seen) return;
      this.dataNoticeSeen = seen;
      this.dataNotice.set(
        info.updated
          ? `You're now on Job Tracker ${info.version}, with all your jobs, profile and resume. ${info.updated.message ?? ''}`.trim()
          : info.copiedFrom
            ? `Your data from the older copy in ${info.copiedFrom} was copied to ${dataDirectory}. That copy is unchanged; you can delete it.`
            : `Your jobs, profile and resume are kept in ${dataDirectory}. New versions find them there, so updating keeps them.`,
      );
    } catch {
      // An older backend or no connection: no notice.
    }
  }

  /** "OK": don't say it again (until data is copied from an older copy). */
  dataNoticeOk(): void {
    localStorage.setItem(DATA_NOTICE_KEY, this.dataNoticeSeen);
    this.dataNotice.set(null);
  }

  /** "Later": hide the notice until the next release. */
  updateLater(): void {
    const update = this.update();
    if (update) localStorage.setItem(UPDATE_LATER_KEY, update.version);
    this.update.set(null);
  }

  /** Your AI app may have added or changed jobs while the page was open. */
  async refresh(): Promise<void> {
    this.today.set(new Date());
    try {
      this.jobs.set(await this.api.list());
      this.error.set(null);
    } catch {
      this.error.set('Could not reach the API. Is the backend running?');
    }
    await Promise.all([this.checkAiStatus(), this.checkFound(), this.loadMatches()]);
  }

  // ---- the Add job / Edit job window (see jobs/job-dialog.ts) ----

  openNew(): void {
    this.editing.set(null);
    this.dialogOpen.set(true);
  }

  openEdit(job: Job): void {
    this.editing.set(job);
    this.dialogOpen.set(true);
  }

  closeDialog(): void {
    this.dialogOpen.set(false);
  }

  /** Added or updated (or found changed elsewhere): show that version in the list. */
  showSaved(job: Job): void {
    this.jobs.update((list) =>
      list.some((j) => j.id === job.id) ? list.map((j) => (j.id === job.id ? job : j)) : [job, ...list],
    );
    void this.loadMatches();
  }

  removeFromList(id: string): void {
    this.jobs.update((list) => list.filter((j) => j.id !== id));
  }
}
