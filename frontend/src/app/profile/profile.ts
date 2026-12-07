import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, inject, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Resume } from '../jobs/job.model';
import { JobService } from '../jobs/job.service';

/** "Your profile": about you and your resume, which your AI app reads to judge fit and draft cover letters. */
@Component({
  selector: 'app-profile',
  imports: [FormsModule],
  templateUrl: './profile.html',
  styleUrl: './profile.css',
})
export class Profile implements OnInit {
  private readonly api = inject(JobService);

  readonly close = output<void>();

  about = '';
  readonly aboutState = signal<'idle' | 'saved' | 'error'>('idle');

  readonly resume = signal<Resume>({ hasResume: false });
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  /** 'view' shows the saved text; 'edit' lets the user paste or change it. */
  readonly mode = signal<'none' | 'view' | 'edit'>('none');
  draft = '';

  async ngOnInit(): Promise<void> {
    try {
      this.about = await this.api.getProfile();
      this.resume.set(await this.api.getResume());
    } catch {
      this.error.set("Couldn't load your profile.");
    }
  }

  async saveAbout(): Promise<void> {
    try {
      await this.api.saveProfile(this.about);
      this.aboutState.set('saved');
      setTimeout(() => this.aboutState.set('idle'), 1500);
    } catch {
      this.aboutState.set('error');
    }
  }

  async upload(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;
    await this.run(() => this.api.uploadResume(file));
    if (this.resume().hasResume) this.mode.set('view');
  }

  startPaste(): void {
    this.draft = this.resume().text ?? '';
    this.mode.set('edit');
  }

  async saveText(): Promise<void> {
    await this.run(() => this.api.saveResumeText(this.draft, this.resume().fileName ?? 'Pasted text'));
    if (!this.error()) this.mode.set('view');
  }

  async remove(): Promise<void> {
    if (!confirm('Remove your resume from Job Tracker? Your AI app will no longer see it.')) return;
    await this.run(async () => {
      await this.api.deleteResume();
      return { hasResume: false };
    });
    this.mode.set('none');
  }

  toggleView(): void {
    this.mode.set(this.mode() === 'view' ? 'none' : 'view');
  }

  private async run(action: () => Promise<Resume>): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      this.resume.set(await action());
    } catch (e) {
      const detail = e instanceof HttpErrorResponse ? e.error?.detail : null;
      this.error.set(detail ?? "That didn't work. Try again, or paste the text instead.");
    } finally {
      this.busy.set(false);
    }
  }
}
