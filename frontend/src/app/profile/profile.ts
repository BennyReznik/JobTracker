import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, inject, output, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Resume } from '../jobs/job.model';
import { JobService } from '../jobs/job.service';
import { Modal } from '../modal';

/** The resume being edited: one of the saved ones, or 'new' for text being pasted. */
type Editing = string | 'new' | null;

/** "Your profile": about you and your resumes, which your AI app reads to judge fit and draft cover letters. */
@Component({
  selector: 'app-profile',
  imports: [FormsModule, Modal, NgTemplateOutlet],
  templateUrl: './profile.html',
  styleUrl: './profile.css',
})
export class Profile implements OnInit {
  private readonly api = inject(JobService);

  readonly close = output<void>();

  about = '';
  /** As last saved, to notice unsaved edits. */
  private savedAbout = '';
  readonly aboutState = signal<'idle' | 'saved' | 'error'>('idle');

  readonly resumes = signal<Resume[]>([]);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  /** The resume whose text is shown. */
  readonly viewing = signal<string | null>(null);
  readonly editing = signal<Editing>(null);
  draftName = '';
  draft = '';
  /** The draft as it was opened. */
  private opened = { name: '', text: '' };

  async ngOnInit(): Promise<void> {
    try {
      this.about = this.savedAbout = await this.api.getProfile();
      this.resumes.set(await this.api.getResumes());
    } catch {
      this.error.set("Couldn't load your profile.");
    }
  }

  /** The ✕, Escape or a click outside the window: asks first when there are unsaved edits. */
  dismiss(): void {
    const draftChanged = this.editing() !== null && (this.draft !== this.opened.text || this.draftName !== this.opened.name);
    const unsaved = this.about !== this.savedAbout || draftChanged;
    if (!unsaved || confirm('Close without saving your changes?')) this.close.emit();
  }

  async saveAbout(): Promise<void> {
    const about = this.about;
    try {
      await this.api.saveProfile(about);
      this.savedAbout = about;
      this.aboutState.set('saved');
      setTimeout(() => this.aboutState.set('idle'), 1500);
    } catch {
      this.aboutState.set('error');
    }
  }

  /** Adds the file as another resume, or makes it the new file of `replace`. */
  async upload(event: Event, replace?: Resume): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;
    await this.run(async () => this.keep(await this.api.uploadResume(file, replace?.id)));
  }

  paste(): void {
    this.edit('new', '', '');
  }

  startEdit(r: Resume): void {
    this.edit(r.id, r.name, r.text);
  }

  async saveDraft(): Promise<void> {
    const id = this.editing();
    if (!id) return;
    const name = this.draftName.trim();
    await this.run(async () =>
      this.keep(id === 'new' ? await this.api.addResume(name, this.draft) : await this.api.updateResume(id, name, this.draft)),
    );
  }

  async remove(r: Resume): Promise<void> {
    if (!confirm(`Remove the resume "${r.name}" from Job Tracker? Jobs you sent it to keep its name.`)) return;
    await this.run(async () => {
      await this.api.deleteResume(r.id);
      this.resumes.update((all) => all.filter((x) => x.id !== r.id));
    });
  }

  toggleView(r: Resume): void {
    this.viewing.set(this.viewing() === r.id ? null : r.id);
  }

  private edit(id: Editing, name: string, text: string): void {
    this.error.set(null);
    this.viewing.set(null);
    this.draftName = name;
    this.draft = text;
    this.opened = { name, text };
    this.editing.set(id);
  }

  /** Puts a saved resume in the list and shows its text, to check what was read. */
  private keep(saved: Resume): void {
    this.resumes.update((all) => (all.some((r) => r.id === saved.id) ? all.map((r) => (r.id === saved.id ? saved : r)) : [...all, saved]));
    this.editing.set(null);
    this.viewing.set(saved.id);
  }

  private async run(action: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      await action();
    } catch (e) {
      const detail = e instanceof HttpErrorResponse ? e.error?.detail : null;
      this.error.set(detail ?? "That didn't work. Try again, or paste the text instead.");
    } finally {
      this.busy.set(false);
    }
  }
}
