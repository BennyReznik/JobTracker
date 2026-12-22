import { AppInfo, Job, JobInput, Resume, Settings, Update } from './job.model';
import { JobMatches, JobPosting } from './match';

/** Test helpers shared by the specs. Not part of the app (nothing outside the specs imports this file). */

/** A job with sensible defaults; its id is the company name unless given. */
export const job = (over: Partial<Job>): Job => ({
  id: over.company ?? 'id',
  company: 'Acme',
  role: 'Engineer',
  status: 'applied',
  applied: null,
  nextStep: null,
  nextDate: null,
  url: null,
  notes: null,
  location: null,
  carMin: null,
  carMax: null,
  carNote: null,
  transitMin: null,
  transitMax: null,
  transitNote: null,
  resume: null,
  updatedUtc: '2026-12-01T10:00:00Z',
  ...over,
});

/** A saved resume; its id is the name in lower case. */
export const resume = (name: string, over: Partial<Resume> = {}): Resume => ({
  id: name.toLowerCase(),
  name,
  fileName: `${name}.pdf`,
  savedUtc: '2026-12-01T10:00:00Z',
  words: 300,
  text: `${name} developer`,
  ...over,
});

/** A JobService that keeps everything in memory. */
export class FakeJobService {
  jobs: Job[] = [];
  connected = true;
  saved: JobInput[] = [];

  list = vi.fn(async () => this.jobs);
  matches: JobMatches = { matches: {}, reading: 0 };
  getMatches = vi.fn(async () => this.matches);
  posting: JobPosting = { text: null, linkFailed: false, match: { percent: null, have: [], missing: [], why: 'noDescription', resume: null, sent: false, resumes: [] } };
  getPosting = vi.fn(async (_id: string) => this.posting);
  savePosting = vi.fn(async (_id: string, text: string) => ({ ...this.posting, text }));
  resumes: Resume[] = [];
  getResumes = vi.fn(async () => this.resumes);
  getSettings = vi.fn(async () => ({ leaveFrom: '08:00', leaveTo: '09:00', remindAfterDays: this.remindAfterDays }));
  remindAfterDays = 14;
  remindLater = vi.fn(async (_ids: string[]) => '2026-12-22');
  closeNoResponse = vi.fn(async (ids: string[]) => this.jobs.filter((j) => ids.includes(j.id)).map((j): Job => ({ ...j, status: 'noResponse' })));
  saveSettings = vi.fn(async (_settings: Settings) => undefined);
  getAiStatus = vi.fn(async () => ({ connected: this.connected }));
  newRelease: Update | null = null;
  getUpdate = vi.fn(async () => this.newRelease);
  appInfo: AppInfo = { name: 'JobTracker', standalone: false, dataDirectory: null, copiedFrom: null };
  getAppInfo = vi.fn(async () => this.appInfo);
  foundCount = 0;
  getFoundCount = vi.fn(async () => this.foundCount);
  create = vi.fn(async (input: JobInput) => {
    this.saved.push(input);
    return { ...input, id: 'new', updatedUtc: '2026-12-06T10:00:00Z' } as Job;
  });
  update = vi.fn(async (id: string, input: JobInput, _openedVersion?: string) => {
    this.saved.push(input);
    return { ...input, id, updatedUtc: '2026-12-06T10:00:00Z' } as Job;
  });
  remove = vi.fn(async () => undefined);
}
