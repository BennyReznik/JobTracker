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

  /** Counts the days without a response from today for these jobs; gives today's date. */
  remindLater(ids: string[]): Promise<string> {
    return firstValueFrom(this.http.post<{ remindFrom: string }>('/api/jobs/remind-later', { ids })).then((r) => r.remindFrom);
  }

  /** Closes these jobs as No response, except any that isn't on Applied anymore; gives the jobs as they are now. */
  closeNoResponse(ids: string[]): Promise<Job[]> {
    return firstValueFrom(this.http.post<Job[]>('/api/jobs/no-response', { ids }));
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

  getResumes(): Promise<Resume[]> {
    return firstValueFrom(this.http.get<Resume[]>('/api/resumes'));
  }

  /** Sends a .pdf, .docx, .txt or .md file; the server keeps only its text. `replace`: the resume it's the new file of. */
  uploadResume(file: File, replace?: string): Promise<Resume> {
    const body = new FormData();
    body.append('file', file, file.name);
    return firstValueFrom(this.http.post<Resume>('/api/resumes/upload', body, { params: replace ? { replace } : {} }));
  }

  addResume(name: string, text: string): Promise<Resume> {
    return firstValueFrom(this.http.post<Resume>('/api/resumes', { name, text }));
  }

  updateResume(id: string, name: string, text: string): Promise<Resume> {
    return firstValueFrom(this.http.put<Resume>(`/api/resumes/${id}`, { name, text }));
  }

  deleteResume(id: string): Promise<void> {
    return firstValueFrom(this.http.delete<void>(`/api/resumes/${id}`));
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