import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Job, JobInput, Resume, Settings } from './job.model';

@Injectable({ providedIn: 'root' })
export class JobService {
  private readonly http = inject(HttpClient);

  list(): Promise<Job[]> {
    return firstValueFrom(this.http.get<Job[]>('/api/jobs'));
  }

  create(job: JobInput): Promise<Job> {
    return firstValueFrom(this.http.post<Job>('/api/jobs', job));
  }

  update(id: string, job: JobInput): Promise<Job> {
    return firstValueFrom(this.http.put<Job>(`/api/jobs/${id}`, job));
  }

  remove(id: string): Promise<void> {
    return firstValueFrom(this.http.delete<void>(`/api/jobs/${id}`));
  }

  getSettings(): Promise<Settings> {
    return firstValueFrom(this.http.get<Settings>('/api/settings'));
  }

  saveSettings(settings: Settings): Promise<Settings> {
    return firstValueFrom(this.http.put<Settings>('/api/settings', settings));
  }

  // ---- About you (read by your AI app) ----

  getProfile(): Promise<string> {
    return firstValueFrom(this.http.get<{ profile: string | null }>('/api/profile')).then((r) => r.profile ?? '');
  }

  saveProfile(profile: string): Promise<void> {
    return firstValueFrom(this.http.put<unknown>('/api/profile', { profile })).then(() => undefined);
  }

  /** Whether an AI app has used the connector yet. */
  getAiStatus(): Promise<{ connected: boolean; sinceUtc?: string | null }> {
    return firstValueFrom(this.http.get<{ connected: boolean; sinceUtc?: string | null }>('/api/ai/status'));
  }

  getResume(): Promise<Resume> {
    return firstValueFrom(this.http.get<Resume>('/api/resume'));
  }

  /** Sends a .pdf, .docx, .txt or .md file; the server keeps only its text. */
  uploadResume(file: File): Promise<Resume> {
    const body = new FormData();
    body.append('file', file, file.name);
    return firstValueFrom(this.http.post<Resume>('/api/resume/upload', body));
  }

  saveResumeText(text: string, fileName: string | null): Promise<Resume> {
    return firstValueFrom(this.http.put<Resume>('/api/resume', { text, fileName }));
  }

  deleteResume(): Promise<void> {
    return firstValueFrom(this.http.delete<void>('/api/resume'));
  }
}