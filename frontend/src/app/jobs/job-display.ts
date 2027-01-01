import { Job, JobGroup, JobSort, JobStatus, STATUS_SORT_ORDER, isActive } from './job.model';

/** How the job list shows and orders jobs. Plain functions, so they're easy to test. */

/**
 * How many days ago the user applied, when it's time for a reminder that no response came: the job is still "applied",
 * and `remindAfter` days have passed since then, or since "Remind me later". Null when there's nothing to remind about:
 * also with reminders off (0), without an applied date, or while a next step is still planned.
 */
export function daysWithoutResponse(job: Job, remindAfter: number, today = new Date()): number | null {
  if (remindAfter <= 0 || job.status !== 'applied' || !job.applied) return null;
  if (job.nextDate && daysSince(job.nextDate, today) <= 0) return null;
  const from = job.remindFrom && job.remindFrom > job.applied ? job.remindFrom : job.applied;
  return daysSince(from, today) >= remindAfter ? daysSince(job.applied, today) : null;
}

/** Whole days from a yyyy-mm-dd date until today; negative for a date to come. */
function daysSince(date: string, today: Date): number {
  const start = new Date(today);
  start.setHours(0, 0, 0, 0);
  return Math.round((start.getTime() - new Date(date + 'T00:00:00').getTime()) / 86400000);
}

/** How many days a job has waited for a response: it's still on Applied. Null for the others, or without an applied date. */
export function waitingDays(job: Job, today = new Date()): number | null {
  return job.status === 'applied' && job.applied ? Math.max(0, daysSince(job.applied, today)) : null;
}

/** The one group a job is in. `followUp`: the jobs to remind about, by id. */
export function groupOf(job: Job, followUp: Record<string, number>, today = new Date()): JobGroup {
  if (!isActive(job.status)) return 'closed';
  if (job.id in followUp || job.status === 'offer' || dueState(job.nextDate, today)) return 'needsYou';
  return job.status === 'wishlist' ? 'saved' : 'inProgress';
}

export function groupJobs(jobs: Job[], followUp: Record<string, number>, today = new Date()): Record<JobGroup, Job[]> {
  const result: Record<JobGroup, Job[]> = { needsYou: [], inProgress: [], saved: [], closed: [] };
  for (const j of jobs) result[groupOf(j, followUp, today)].push(j);
  return result;
}

/** The jobs with the search text in the company, role, location or notes; case ignored. */
export function filterJobs(jobs: Job[], search: string): Job[] {
  const q = search.trim().toLowerCase();
  if (!q) return jobs;
  return jobs.filter((j) => [j.company, j.role, j.location, j.notes].some((v) => v?.toLowerCase().includes(q)));
}

/** 'updated' keeps the API order (most recently updated first). */
export function sortJobs(list: Job[], sort: JobSort): Job[] {
  if (sort === 'updated') return list;
  if (sort === 'status') {
    // Stable sort: within a status, jobs keep the last-updated order.
    const rank = (s: JobStatus) => STATUS_SORT_ORDER.indexOf(s);
    return [...list].sort((a, b) => rank(a.status) - rank(b.status));
  }
  const dir = sort === 'applied-desc' ? -1 : 1;
  return [...list].sort((a, b) => {
    if (!a.applied || !b.applied) return (a.applied ? 0 : 1) - (b.applied ? 0 : 1); // no date → last
    return a.applied.localeCompare(b.applied) * dir; // yyyy-mm-dd sorts as text
  });
}

/**
 * Arrival times for a commute of min–max minutes: earliest (leave at the start of the window + min)
 * to latest (end of the window + max). Times are "HH:mm".
 */
export function arrival(min: number | null, max: number | null, leaveFrom: string, leaveTo: string): string | null {
  if (min == null && max == null) return null;
  const lo = min ?? max!;
  const hi = max ?? min!;
  return `${clock(minutes(leaveFrom) + lo)}–${clock(minutes(leaveTo) + hi)}`;
}

export function duration(min: number | null, max: number | null): string | null {
  if (min == null && max == null) return null;
  if (min == null || max == null || min === max) return `${min ?? max} min`;
  return `${min}–${max} min`;
}

/** A next-step date in the past is overdue; one within 3 days is soon. */
export function dueState(nextDate: string | null, today = new Date()): 'overdue' | 'soon' | null {
  if (!nextDate) return null;
  const days = -daysSince(nextDate, today);
  if (days < 0) return 'overdue';
  if (days <= 3) return 'soon';
  return null;
}

function minutes(hhmm: string): number {
  const [h, m] = hhmm.split(':').map(Number);
  return h * 60 + m;
}

/** Minutes since midnight as "HH:mm", wrapping past midnight. */
function clock(totalMinutes: number): string {
  const t = ((totalMinutes % 1440) + 1440) % 1440;
  return `${Math.floor(t / 60).toString().padStart(2, '0')}:${(t % 60).toString().padStart(2, '0')}`;
}
