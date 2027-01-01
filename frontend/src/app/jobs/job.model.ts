export type JobStatus =
  | 'wishlist'
  | 'applied'
  | 'interviewing'
  | 'offer'
  | 'rejected'
  | 'withdrawn'
  | 'skipped'
  | 'noResponse';

export interface StatusInfo {
  value: JobStatus;
  label: string;
  color: string;
}

export const STATUSES: StatusInfo[] = [
  { value: 'wishlist', label: 'Wishlist', color: 'var(--s-wish)' },
  { value: 'applied', label: 'Applied', color: 'var(--s-app)' },
  { value: 'interviewing', label: 'Interviewing', color: 'var(--s-int)' },
  { value: 'offer', label: 'Offer', color: 'var(--s-off)' },
  { value: 'rejected', label: 'Rejected', color: 'var(--s-rej)' },
  { value: 'withdrawn', label: 'Withdrawn', color: 'var(--s-wish)' },
  { value: 'skipped', label: 'Skipped', color: 'var(--s-wish)' },
  { value: 'noResponse', label: 'No response', color: 'var(--s-wish)' },
];

/** Statuses that are finished: in the "Closed" group. Skipped = decided not to apply (reason in notes). No response = applied long ago, no answer expected. */
export const CLOSED_STATUSES: readonly JobStatus[] = ['rejected', 'withdrawn', 'skipped', 'noResponse'];

export const isActive = (s: JobStatus): boolean => !CLOSED_STATUSES.includes(s);

/** The tracker's groups; each job is in exactly one (see groupOf in job-display.ts). */
export type JobGroup = 'needsYou' | 'inProgress' | 'saved' | 'closed';

export const GROUPS: { value: JobGroup; label: string; about: string }[] = [
  { value: 'needsYou', label: 'Needs you', about: 'No response for a while, a next step that is due, or an offer' },
  { value: 'inProgress', label: 'In progress', about: 'Your other applications and interviews' },
  { value: 'saved', label: 'Saved', about: 'On the wishlist, to apply later' },
  { value: 'closed', label: 'Closed', about: 'Rejected, withdrawn, skipped or no response' },
];

/** A reminded job this many days old gets the question whether to close it as No response. */
export const LONG_AGO_DAYS = 30;

/** The choices for when to remind about jobs without a response, in days; 0 is never. */
export const REMIND_CHOICES: { days: number; label: string }[] = [
  { days: 0, label: 'Never' },
  { days: 5, label: '5 days' },
  { days: 7, label: '1 week' },
  { days: 10, label: '10 days' },
  { days: 14, label: '2 weeks' },
  { days: 21, label: '3 weeks' },
  { days: 30, label: '30 days' },
  { days: 45, label: '45 days' },
  { days: 60, label: '60 days' },
];

/** List order. Jobs without an apply date always go last when sorting by date. */
export type JobSort = 'updated' | 'applied-desc' | 'applied-asc' | 'status';

export const SORTS: { value: JobSort; label: string }[] = [
  { value: 'updated', label: 'Last updated' },
  { value: 'applied-desc', label: 'Applied: newest first' },
  { value: 'applied-asc', label: 'Applied: oldest first' },
  { value: 'status', label: 'Status (rejected last)' },
];

/** Order for the "Status" sort: furthest along first, rejected at the bottom. */
export const STATUS_SORT_ORDER: readonly JobStatus[] = [
  'offer', 'interviewing', 'applied', 'wishlist', 'noResponse', 'withdrawn', 'rejected', 'skipped',
];

/** What the form edits and the API accepts. */
export interface JobInput {
  company: string;
  role: string;
  status: JobStatus;
  applied: string | null; // yyyy-mm-dd
  nextStep: string | null;
  nextDate: string | null; // yyyy-mm-dd
  url: string | null;
  notes: string | null;
  location: string | null;
  carMin: number | null;
  carMax: number | null;
  carNote: string | null;
  transitMin: number | null;
  transitMax: number | null;
  transitNote: string | null;
  /** The name of the resume the user sent. */
  resume: string | null;
}

/** What the API returns. */
export interface Job extends JobInput {
  id: string;
  updatedUtc: string;
  /** "Remind me later" was clicked on this day (yyyy-mm-dd). */
  remindFrom?: string | null;
}

/** The part of a job that can be edited. */
export function toInput(job: Job): JobInput {
  const { id: _id, updatedUtc: _u, remindFrom: _r, ...input } = job;
  return input;
}

export interface Settings {
  leaveFrom: string; // HH:mm
  leaveTo: string; // HH:mm
  /** Remind about jobs applied to this many days ago without a response; 0 for never. */
  remindAfterDays: number;
}

export function emptyJob(): JobInput {
  return {
    company: '',
    role: '',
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
  };
}

/** A resume, for the match percentage and for AI apps to judge fit and draft cover letters (only its text is kept). */
export interface Resume {
  id: string;
  /** What the user calls it, e.g. "Backend"; jobs remember the resume sent by it. */
  name: string;
  fileName: string;
  savedUtc: string;
  words: number;
  text: string;
}

/**
 * A newer release than the one running: shown at the top of the page. `download` is the file for this computer;
 * `canInstall` says "Update now" can download, check and start it from the page (see update/update-bar.ts).
 */
export interface Update {
  version: string;
  url: string;
  current: string;
  download?: string | null;
  canInstall?: boolean;
}

/**
 * Which app answers, its version, and for the downloaded program where its data is, whether it was copied from an
 * older copy, and what the last update did with the old version's folder (message is null while it's being removed).
 */
export interface AppInfo {
  name: string;
  version?: string;
  standalone: boolean;
  dataDirectory: string | null;
  copiedFrom: string | null;
  updated?: { from: string; message: string | null } | null;
}
