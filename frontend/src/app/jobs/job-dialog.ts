import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Modal } from '../modal';
import { Job, JobInput, STATUSES, emptyJob } from './job.model';
import { JobService } from './job.service';
import { JobPosting } from './match';
import { MatchView } from './match-view';

/**
 * The Add job / Edit job window. It saves and deletes the job itself and tells the page what changed.
 * If the job was changed elsewhere (usually by the AI) after the window opened, the save is refused:
 * the window keeps the user's edits and lets them load the latest version or save theirs anyway.
 */
@Component({
  selector: 'app-job-dialog',
  imports: [FormsModule, MatchView, Modal],
  templateUrl: './job-dialog.html',
  styleUrl: './job-dialog.css',
})
export class JobDialog implements OnInit {
  private readonly api = inject(JobService);

  /** The job to edit, or null to add a new one. */
  readonly job = input<Job | null>(null);

  readonly close = output<void>();
  /** Added or updated. */
  readonly saved = output<Job>();
  readonly deleted = output<string>();
  /** The newer version found when saving was refused, so the list can show it. */
  readonly changedElsewhere = output<Job>();
  /** "Open the chat" in the Add job tip. */
  readonly openChat = output<void>();

  readonly statuses = STATUSES;
  /** The version this window edits (the opened job, or the newer one after "Save mine anyway"). */
  readonly editing = signal<Job | null>(null);
  /** The job as saved elsewhere after this window was opened; set when Save was refused. */
  readonly conflict = signal<Job | null>(null);
  readonly error = signal<string | null>(null);
  form: JobInput = emptyJob();
  /** The job's posting as saved, and its match with the resume; null for a new job or while it loads. */
  readonly posting = signal<JobPosting | null>(null);
  /** The posting's text in the window. */
  postingText = '';
  /** The fields as opened or last saved, to notice unsaved edits. */
  private savedForm = '';

  /** The names of the saved resumes, for "Resume sent". */
  readonly resumes = signal<string[]>([]);

  ngOnInit(): void {
    this.load(this.job());
    void this.loadResumes();
  }

  private load(job: Job | null): void {
    this.editing.set(job);
    this.conflict.set(null);
    this.posting.set(null);
    this.postingText = '';
    this.error.set(null);
    if (job) {
      void this.loadPosting(job.id);
      const { id: _id, updatedUtc: _u, remindFrom: _r, ...input } = job;
      this.form = { ...input };
    } else {
      this.form = emptyJob();
    }
    this.savedForm = JSON.stringify(normalize(this.form));
  }

  private async loadResumes(): Promise<void> {
    try {
      this.resumes.set((await this.api.getResumes()).map((r) => r.name));
    } catch {
      // The job keeps the one it has.
    }
  }

  private async loadPosting(id: string): Promise<void> {
    try {
      const posting = await this.api.getPosting(id);
      if (this.editing()?.id !== id) return;
      this.posting.set(posting);
      // Not over something pasted while it loaded.
      if (!this.postingText) this.postingText = posting.text ?? '';
    } catch {
      // The job can be edited without it.
    }
  }

  /** Saves the posting's text when it was changed; false when that failed. */
  private async savePosting(job: Job): Promise<boolean> {
    const text = this.postingText.trim();
    if (text === (this.posting()?.text ?? '')) return true;
    try {
      this.posting.set(await this.api.savePosting(job.id, text));
      return true;
    } catch {
      // The job itself is saved: the next Save must not add it again, or think it was changed elsewhere.
      this.editing.set(job);
      this.error.set("The job was saved, but the posting's text wasn't. Try again.");
      return false;
    }
  }

  private unsaved(): boolean {
    return (
      JSON.stringify(normalize(this.form)) !== this.savedForm ||
      this.postingText.trim() !== (this.posting()?.text ?? '').trim()
    );
  }

  private mayDiscard(): boolean {
    return !this.unsaved() || confirm('Close without saving your changes?');
  }

  /** The ✕, Escape or a click outside the window: asks first when there are unsaved edits. Cancel doesn't ask. */
  dismiss(): void {
    if (this.mayDiscard()) this.close.emit();
  }

  /** "Open the chat" closes this window too. */
  leaveForChat(): void {
    if (this.mayDiscard()) this.openChat.emit();
  }

  async save(): Promise<void> {
    if (!this.form.company.trim() && !this.form.role.trim()) return;
    const payload = normalize(this.form);
    try {
      const current = this.editing();
      // Send the version this window opened, so changes made meanwhile (e.g. by the AI app) aren't overwritten.
      const saved = current
        ? await this.api.update(current.id, payload, current.updatedUtc)
        : await this.api.create(payload);
      this.error.set(null);
      this.conflict.set(null);
      this.savedForm = JSON.stringify(payload);
      const complete = await this.savePosting(saved);
      this.saved.emit(saved);
      if (complete) this.close.emit();
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 409 && e.error?.id) {
        // Keep the window and the user's edits; show the newer version in the list and let them choose.
        this.conflict.set(e.error as Job);
        this.changedElsewhere.emit(e.error as Job);
        return;
      }
      this.error.set(validationMessage(e) ?? 'Saving failed. Check the fields and try again.');
    }
  }

  /** Throws away the edits in the window and shows the job as it is now. */
  loadLatest(): void {
    const latest = this.conflict();
    if (latest) this.load(latest);
  }

  /** Saves the edits in the window over the newer version. */
  async saveMineAnyway(): Promise<void> {
    const latest = this.conflict();
    if (!latest) return;
    this.editing.set(latest);
    this.conflict.set(null);
    await this.save();
  }

  async remove(): Promise<void> {
    const current = this.editing();
    if (!current || !confirm(`Delete "${current.company} – ${current.role}"?`)) return;
    try {
      await this.api.remove(current.id);
      this.deleted.emit(current.id);
      this.close.emit();
    } catch {
      this.error.set('Delete failed.');
    }
  }
}

/** The server's reasons from a 400 validation reply, e.g. "Car max (20 min) is less than car min (45 min)." */
function validationMessage(e: unknown): string | null {
  if (!(e instanceof HttpErrorResponse) || e.status !== 400) return null;
  const errors = e.error?.errors as Record<string, string[]> | undefined;
  const messages = errors ? Object.values(errors).flat() : [];
  return messages.length ? messages.join(' ') : null;
}

/** Empty inputs become null so the API stores them as missing. */
function normalize(f: JobInput): JobInput {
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
    resume: s(f.resume),
  };
}
