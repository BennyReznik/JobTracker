import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Job } from '../jobs/job.model';

/** A job found on a watched company's job board, waiting to be added or skipped. */
export interface FoundJob {
  id: string;
  company: string;
  role: string;
  location: string | null;
  remote: boolean | null;
  url: string;
  postedUtc: string | null;
  snippet: string | null;
  foundUtc: string;
}

/** A company whose job board Job Tracker reads every few hours. */
export interface WatchedCompany {
  id: string;
  name: string;
  boardLabel: string;
  careersUrl: string | null;
  lastCheckedUtc: string | null;
  lastError: string | null;
  lastJobCount: number | null;
}

/** What to look for on the boards: comma-separated words and places. */
export interface SearchSettings {
  keywords: string;
  locations: string;
  exclude: string;
  checkEveryHours: number;
}

export interface CheckResult {
  companies: number;
  newJobs: number;
  failed: number;
}

/** The program's reason (a problem's detail), or a fallback. */
export function problemText(e: unknown, fallback: string): string {
  return e instanceof HttpErrorResponse && typeof e.error?.detail === 'string' ? e.error.detail : fallback;
}

/** Job search: the watched companies, the Found inbox and what to look for (see Search/ in the backend). */
@Injectable({ providedIn: 'root' })
export class SearchService {
  private readonly http = inject(HttpClient);

  found(): Promise<FoundJob[]> {
    return firstValueFrom(this.http.get<FoundJob[]>('/api/search/found'));
  }

  count(): Promise<number> {
    return firstValueFrom(this.http.get<{ count: number }>('/api/search/found/count')).then((r) => r.count);
  }

  add(id: string): Promise<Job> {
    return firstValueFrom(this.http.post<Job>(`/api/search/found/${id}/add`, null));
  }

  skip(id: string, reason: string): Promise<Job> {
    return firstValueFrom(this.http.post<Job>(`/api/search/found/${id}/skip`, { reason }));
  }

  companies(): Promise<WatchedCompany[]> {
    return firstValueFrom(this.http.get<WatchedCompany[]>('/api/search/companies'));
  }

  /** Watches the company behind a careers page or job-board link; throws with the reason if it can't. */
  watch(input: string): Promise<{ company: WatchedCompany; newJobs: number }> {
    return firstValueFrom(this.http.post<{ company: WatchedCompany; newJobs: number }>('/api/search/companies', { input }));
  }

  unwatch(id: string): Promise<void> {
    return firstValueFrom(this.http.delete<void>(`/api/search/companies/${id}`));
  }

  /** Reads every watched board now. */
  check(): Promise<CheckResult> {
    return firstValueFrom(this.http.post<CheckResult>('/api/search/check', null));
  }

  getSettings(): Promise<SearchSettings> {
    return firstValueFrom(this.http.get<SearchSettings>('/api/search/settings'));
  }

  saveSettings(settings: SearchSettings): Promise<SearchSettings> {
    return firstValueFrom(this.http.put<SearchSettings>('/api/search/settings', settings));
  }
}
