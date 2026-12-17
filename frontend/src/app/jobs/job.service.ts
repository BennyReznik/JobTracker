import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { AppInfo, Job, JobInput, Resume, Settings, Update } from './job.model';
import { JobMatches, JobPosting } from './match';

@Injectable({ providedIn: 'root' })
export class JobService {
  private readonly http = inject(HttpClient);

  list(): Promise<Job[]> {
    return firstValueFrom(this.http.get<Job[]>('/api/jobs'));
  }

  create(job: JobInput): Promise<Job> {
    return firstValueFrom(this.http.post<Job>('/api/jobs', job));
  }

  /**
   * Saves a job. With `openedVersion` (the job's updatedUtc when the form was opened), the server refuses
   * with 409 and the current job if it changed since, for example because the AI app updated it.
   */
  update(id: string, job: JobInput, openedVersion?: string): Promise<Job> {
    const headers = openedVersion ? { 'If-Match': `"${openedVersion}"` } : undefined;
    return firstValueFrom(this.http.put<Job>(`/api/jobs/${id}`, job, { headers }));
  }

  remove(id: string): Promise<void> {
    return firstValueFrom(this.http.delete<void>(`/api/jobs/${id}`));
  }

  /** How well the tracked jobs match the resume. */
  getMatches(): Promise<JobMatches> {
    return firstValueFrom(this.http.get<JobMatches>('/api/jobs/matches'));
  }

  getPosting(id: string): Promise<JobPosting> {
    return firstValueFrom(this.http.get<JobPosting>(`/api/jobs/${id}/posting`));
  }

  /** Keeps the posting's text for the match; empty removes it. */
  savePosting(id: string, text: string): Promise<JobPosting> {
    return firstValueFrom(this.http.put<JobPosting>(`/api/jobs/${id}/posting`, { text }));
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

  /** A newer release on GitHub (the downloaded program asks once per start), or null. */
  getAppInfo(): Promise<AppInfo> {
    return firstValueFrom(this.http.get<AppInfo>('/api/app'));
  }

  /** How many found jobs wait in "Found" (see search/found.ts). */
  getFoundCount(): Promise<number> {
    return firstValueFrom(this.http.get<{ count: number }>('/api/search/found/count')).then((r) => r.count);
  }

  getUpdate(): Promise<Update | null> {
    return firstValueFrom(this.http.get<Update>('/api/update', { observe: 'response' })).then((r) =>
      r.status === 200 ? r.body : null,
    );
  }
}