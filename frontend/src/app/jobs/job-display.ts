import { Job, JobFilter, JobSort, JobStatus, STATUS_SORT_ORDER, isActive } from './job.model';

/** How the job list shows and orders jobs. Plain functions, so they're easy to test. */

/** The jobs that match the status tile and the search text (company, role, location, notes; case ignored). */
export function filterJobs(jobs: Job[], filter: JobFilter, search: string): Job[] {
  const q = search.trim().toLowerCase();
  return jobs.filter((j) => {
    if (filter === 'active' ? !isActive(j.status) : filter !== 'all' && j.status !== filter) return false;
    if (!q) return true;
    return [j.company, j.role, j.location, j.notes].filter(Boolean).some((v) => v!.toLowerCase().includes(q));
  });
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
  const start = new Date(today);
  start.setHours(0, 0, 0, 0);
  const due = new Date(nextDate + 'T00:00:00');
  const days = Math.round((due.getTime() - start.getTime()) / 86400000);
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
