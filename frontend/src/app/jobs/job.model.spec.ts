import { CLOSED_STATUSES, STATUSES, STATUS_SORT_ORDER, emptyJob, isActive } from './job.model';

describe('job model', () => {
  it('treats rejected, withdrawn, skipped and no response as closed', () => {
    expect(isActive('applied')).toBe(true);
    expect(isActive('wishlist')).toBe(true);
    expect(isActive('interviewing')).toBe(true);
    expect(isActive('offer')).toBe(true);
    expect(CLOSED_STATUSES).toContain('noResponse');
    for (const s of CLOSED_STATUSES) expect(isActive(s)).toBe(false);
  });

  it('lists every status once in the status sort order', () => {
    expect([...STATUS_SORT_ORDER].sort()).toEqual(STATUSES.map((s) => s.value).sort());
  });

  it('starts a new job as applied with every field empty', () => {
    const job = emptyJob();
    expect(job.status).toBe('applied');
    expect(job.company).toBe('');
    const { company, role, status, ...rest } = job;
    expect(Object.values(rest).every((v) => v === null)).toBe(true);
  });
});
