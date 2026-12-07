import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Chat } from './chat';
import { ConnectAi } from './connect-ai';
import { Profile } from './profile';
import {
  Job, JobFilter, JobInput, JobSort, JobStatus, SORTS, STATUSES, STATUS_SORT_ORDER, StatusInfo, emptyJob, isActive,
} from './job.model';
import { JobService } from './job.service';

const FILTER_KEY = 'jobTracker.filter';
const SORT_KEY = 'jobTracker.sort';
const CHAT_HINT_KEY = 'jobTracker.chatHint';

function loadSort(): JobSort {
  const saved = localStorage.getItem(SORT_KEY);
  return SORTS.some((s) => s.value === saved) ? (saved as JobSort) : 'updated';
}

function loadFilter(): JobFilter {
  const saved = localStorage.getItem(FILTER_KEY);
  const valid = ['all', 'active', ...STATUSES.map((s) => s.value)];
  return saved && valid.includes(saved) ? (saved as JobFilter) : 'all';
}

@Component({
  selector: 'app-root',
  imports: [FormsModule, ConnectAi, Profile, Chat],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App implements OnInit {
  private readonly api = inject(JobService);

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

  // Edit dialog state
  readonly editing = signal<Job | null>(null);
  readonly dialogOpen = signal(false);
  /** The job as saved elsewhere (usually by the AI app) after this window was opened; set when Save was refused. */
  readonly conflict = signal<Job | null>(null);
  form: JobInput = emptyJob();

  readonly counts = computed(() => {
    const result: Record<string, number> = { all: this.jobs().length, active: 0 };
    for (const s of STATUSES) result[s.value] = 0;
    for (const j of this.jobs()) {
      result[j.status]++;
      if (isActive(j.status)) result['active']++;
    }
    return result;
  });

  readonly visible = computed(() => {
    const f = this.filter();
    const q = this.search().trim().toLowerCase();
    const filtered = this.jobs().filter((j) => {
      if (f === 'active' ? !isActive(j.status) : f !== 'all' && j.status !== f) return false;
      if (!q) return true;
      return [j.company, j.role, j.location, j.notes]
        .filter(Boolean)
        .some((v) => v!.toLowerCase().includes(q));
    });
    return this.sorted(filtered, this.sort());
  });

  /** 'updated' keeps the API order (most recently updated first). */
  private sorted(list: Job[], sort: JobSort): Job[] {
    if (sort === 'updated') return list;
    if (sort === 'status') {
      // Stable sort: within a status, jobs keep the last-updated order.
      const rank = (s: JobStatus) => STATUS_SORT_ORDER.indexOf(s);
      return [...list].sort((a, b) => rank(a.status) - rank(b.status));
    }
    const dir = sort === 'applied-desc' ? -1 : 1;
    return [...list].sort((a, b) => {
      if (!a.applied || !b.applied) return (a.applied ? 0 : 1) - (b.applied ? 0 : 1); // no date → last
      return a.applied.localeCompare(b.applied) * dir; // yyyy-mm-dd sorts as text
    });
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
      await this.checkAiStatus();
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

  // ---- commute / arrival helpers ----

  private toMinutes(hhmm: string): number {
    const [h, m] = hhmm.split(':').map(Number);
    return h * 60 + m;
  }

  private fmt(totalMinutes: number): string {
    const t = ((totalMinutes % 1440) + 1440) % 1440;
    const h = Math.floor(t / 60).toString().padStart(2, '0');
    const m = (t % 60).toString().padStart(2, '0');
    return `${h}:${m}`;
  }

  /** Earliest arrival (leave at start of window + min) to latest (end of window + max). */
  arrival(min: number | null, max: number | null): string | null {
    if (min == null && max == null) return null;
    const lo = min ?? max!;
    const hi = max ?? min!;
    return `${this.fmt(this.toMinutes(this.leaveFrom()) + lo)}–${this.fmt(this.toMinutes(this.leaveTo()) + hi)}`;
  }

  duration(min: number | null, max: number | null): string | null {
    if (min == null && max == null) return null;
    if (min == null || max == null || min === max) return `${min ?? max} min`;
    return `${min}–${max} min`;
  }

  // ---- next-step due state ----

  dueState(j: Job): 'overdue' | 'soon' | null {
    if (!j.nextDate) return null;
    const today = new Date();
    today.setHours(0, 0, 0, 0);
    const due = new Date(j.nextDate + 'T00:00:00');
    const days = Math.round((due.getTime() - today.getTime()) / 86400000);
    if (days < 0) return 'overdue';
    if (days <= 3) return 'soon';
    return null;
  }

  // ---- settings ----

  async saveLeaveWindow(): Promise<void> {
    try {
      await this.api.saveSettings({ leaveFrom: this.leaveFrom(), leaveTo: this.leaveTo() });
      this.error.set(null);
    } catch {
      this.error.set('Could not save the leaving-time window (use HH:mm).');
    }
  }

  // ---- your AI app ----

  readonly connectOpen = signal(false);
  readonly profileOpen = signal(false);
  /** The chat panel, where the user's own AI answers inside the page. Open when the app starts. */
  readonly chatOpen = signal(true);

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
      // Not over an open window.
      !this.connectOpen() && !this.profileOpen() && !this.dialogOpen() && !this.chatOpen(),
  );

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

  /** Your AI app may have added or changed jobs while the page was open. */
  async refresh(): Promise<void> {
    try {
      this.jobs.set(await this.api.list());
      this.error.set(null);
    } catch {
      this.error.set('Could not reach the API. Is the backend running?');
    }
    await this.checkAiStatus();
  }

  // ---- dialog ----

  openNew(): void {
    this.error.set(null);
    this.conflict.set(null);
    this.editing.set(null);
    this.form = emptyJob();
    this.dialogOpen.set(true);
  }

  openEdit(job: Job): void {
    this.error.set(null);
    this.conflict.set(null);
    this.editing.set(job);
    const { id: _id, updatedUtc: _u, ...input } = job;
    this.form = { ...input };
    this.dialogOpen.set(true);
  }

  closeDialog(): void {
    this.conflict.set(null);
    this.dialogOpen.set(false);
  }

  async save(): Promise<void> {
    if (!this.form.company.trim() && !this.form.role.trim()) return;
    const payload = this.normalize(this.form);
    try {
      const current = this.editing();
      if (current) {
        // Send the version this window opened, so changes made meanwhile (e.g. by the AI app) aren't overwritten.
        const saved = await this.api.update(current.id, payload, current.updatedUtc);
        this.replaceInList(saved);
      } else {
        const saved = await this.api.create(payload);
        this.jobs.update((list) => [saved, ...list]);
      }
      this.error.set(null);
      this.conflict.set(null);
      this.dialogOpen.set(false);
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 409 && e.error?.id) {
        // Keep the window and the user's edits; show the newer version in the list and let them choose.
        this.conflict.set(e.error as Job);
        this.replaceInList(e.error as Job);
        return;
      }
      this.error.set(App.validationMessage(e) ?? 'Saving failed. Check the fields and try again.');
    }
  }

  /** Throws away the edits in the window and shows the job as it is now. */
  loadLatest(): void {
    const latest = this.conflict();
    if (latest) this.openEdit(latest);
  }

  /** Saves the edits in the window over the newer version. */
  async saveMineAnyway(): Promise<void> {
    const latest = this.conflict();
    if (!latest) return;
    this.editing.set(latest);
    this.conflict.set(null);
    await this.save();
  }

  /** The server's reasons from a 400 validation reply, e.g. "Car max (20 min) is less than car min (45 min)." */
  private static validationMessage(e: unknown): string | null {
    if (!(e instanceof HttpErrorResponse) || e.status !== 400) return null;
    const errors = e.error?.errors as Record<string, string[]> | undefined;
    const messages = errors ? Object.values(errors).flat() : [];
    return messages.length ? messages.join(' ') : null;
  }

  private replaceInList(job: Job): void {
    this.jobs.update((list) => list.map((j) => (j.id === job.id ? job : j)));
  }

  async remove(): Promise<void> {
    const current = this.editing();
    if (!current || !confirm(`Delete "${current.company} – ${current.role}"?`)) return;
    try {
      await this.api.remove(current.id);
      this.jobs.update((list) => list.filter((j) => j.id !== current.id));
      this.dialogOpen.set(false);
    } catch {
      this.error.set('Delete failed.');
    }
  }

  /** Empty inputs become null so the API stores them as missing. */
  private normalize(f: JobInput): JobInput {
    const s = (v: string | null) => (v && v.trim() ? v.trim() : null);
    const n = (v: number | null) => (v === null || (v as unknown) === '' ? null : Number(v));
    return {
      ...f,
      company: f.company.trim(),
      role: f.role.trim(),
      applied: s(f.applied),
      nextStep: s(f.nextStep),
      nextDate: s(f.nextDate),
      url: s(f.url),
      notes: s(f.notes),
      location: s(f.location),
      carMin: n(f.carMin),
      carMax: n(f.carMax),
      carNote: s(f.carNote),
      transitMin: n(f.transitMin),
      transitMax: n(f.transitMax),
      transitNote: s(f.transitNote),
    };
  }
}
