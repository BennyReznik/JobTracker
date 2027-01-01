import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Job } from '../jobs/job.model';
import { JobMatch } from '../jobs/match';

export type Workplace = 'onSite' | 'hybrid' | 'remote';

export const WORKPLACES: { value: Workplace; label: string }[] = [
  { value: 'onSite', label: 'On-site' },
  { value: 'hybrid', label: 'Hybrid' },
  { value: 'remote', label: 'Remote' },
];

/** A job on a watched company's job board that isn't in the tracker yet. */
export interface FoundJob {
  id: string;
  company: string;
  role: string;
  location: string | null;
  /** Null when the posting doesn't say. */
  workplace: Workplace | null;
  url: string;
  postedUtc: string | null;
  snippet: string | null;
  foundUtc: string;
  /** How well it matches the resume, in percent; null when that can't be said. */
  match: number | null;
  /** The resume that fits it best; null when there is only one. */
  resume: string | null;
}

/** One job with its whole description and what of it is in the resume. */
export interface FoundJobDetails {
  job: FoundJob;
  description: string | null;
  match: JobMatch;
}

export type FoundSort = 'newest' | 'match';

/** A company whose job board Job Tracker reads every few hours. */
export interface WatchedCompany {
  id: string;
  name: string;
  boardLabel: string;
  /** Only the jobs there are read, e.g. "Israel"; null for everywhere. */
  location: string | null;
  careersUrl: string | null;
  lastCheckedUtc: string | null;
  lastError: string | null;
  lastJobCount: number | null;
}

/** A part of the found jobs: how many there are, how many match the filter, and the first of those. */
export interface FoundList {
  total: number;
  matching: number;
  /** Jobs the workplace filter leaves out only because their posting doesn't say. */
  notStated: number;
  hasResume: boolean;
  /** The names of the user's resumes. */
  resumes: string[];
  jobs: FoundJob[];
}

/** The filter on the found jobs; companyIds is empty for all watched companies. */
export interface FoundFilter {
  keywords: string;
  locations: string;
  exclude: string;
  /** Empty for all; "notStated" for jobs whose posting doesn't say. */
  workplace: Workplace | 'notStated' | '';
  companyIds: string[];
}

/** The filter last used (comma-separated words and places), and how often the boards are read. */
export interface SearchSettings {
  keywords: string;
  locations: string;
  exclude: string;
  workplace: FoundFilter['workplace'];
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

/** Today by the user's clock, as yyyy-mm-dd. */
export function today(now = new Date()): string {
  return [now.getFullYear(), now.getMonth() + 1, now.getDate()].map((n) => String(n).padStart(2, '0')).join('-');
}

/** Job search: the watched companies, the Found inbox and its filter (see Search/ in the backend). */
@Injectable({ providedIn: 'root' })
export class SearchService {
  private readonly http = inject(HttpClient);

  /** The first `take` found jobs that match the filter. */
  found(filter: FoundFilter, sort: FoundSort, take: number): Promise<FoundList> {
    const { companyIds, ...words } = filter;
    // An array goes out as companyId=…&companyId=…, and an empty one not at all.
    const params = { ...words, sort, take, companyId: companyIds };
    return firstValueFrom(this.http.get<FoundList>('/api/search/found', { params }));
  }

  count(): Promise<number> {
    return firstValueFrom(this.http.get<{ count: number }>('/api/search/found/count')).then((r) => r.count);
  }

  details(id: string): Promise<FoundJobDetails> {
    return firstValueFrom(this.http.get<FoundJobDetails>(`/api/search/found/${id}`));
  }

  /** The user applied on that day (yyyy-mm-dd), with that resume if they said which: the job goes into the tracker as Applied. */
  applied(id: string, day: string, resume: string | null): Promise<Job> {
    return firstValueFrom(this.http.post<Job>(`/api/search/found/${id}/applied`, { applied: day, resume }));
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
