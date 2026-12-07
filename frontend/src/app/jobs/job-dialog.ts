import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Job, JobInput, STATUSES, emptyJob } from './job.model';
import { JobService } from './job.service';

/**
 * The Add job / Edit job window. It saves and deletes the job itself and tells the page what changed.
 * If the job was changed elsewhere (usually by the AI) after the window opened, the save is refused:
 * the window keeps the user's edits and lets them load the latest version or save theirs anyway.
 */
@Component({
  selector: 'app-job-dialog',
  imports: [FormsModule],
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

  ngOnInit(): void {
    this.load(this.job());
  }

  private load(job: Job | null): void {
    this.editing.set(job);
    this.conflict.set(null);
    this.error.set(null);
    if (job) {
      const { id: _id, updatedUtc: _u, ...input } = job;
      this.form = { ...input };
    } else {
      this.form = emptyJob();
    }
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
      this.saved.emit(saved);
      this.close.emit();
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
  };
}
