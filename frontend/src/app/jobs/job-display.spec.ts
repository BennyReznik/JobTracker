import { arrival, dueState, duration, filterJobs, sortJobs } from './job-display';
import { job } from './testing';

describe('job display', () => {
  describe('filters and search', () => {
    const jobs = [
      job({ company: 'Northwind', status: 'interviewing', location: 'Springfield' }),
      job({ company: 'Contoso', status: 'rejected', notes: 'Kubernetes and Go' }),
      job({ company: 'Fabrikam', status: 'skipped' }),
      job({ company: 'Litware', status: 'wishlist' }),
    ];
    const names = (list: { company: string }[]) => list.map((j) => j.company);

    it('filters by status, or the active ones', () => {
      expect(names(filterJobs(jobs, 'active', ''))).toEqual(['Northwind', 'Litware']);
      expect(names(filterJobs(jobs, 'rejected', ''))).toEqual(['Contoso']);
      expect(names(filterJobs(jobs, 'all', ''))).toHaveLength(4);
    });

    it('searches company, role, location and notes, ignoring case', () => {
      expect(names(filterJobs(jobs, 'all', 'springfield'))).toEqual(['Northwind']);
      expect(names(filterJobs(jobs, 'all', ' KUBERNETES '))).toEqual(['Contoso']);
    });
  });

  describe('sorting', () => {
    const jobs = [
      job({ company: 'A', status: 'rejected', applied: '2026-11-01' }),
      job({ company: 'B', status: 'offer', applied: null }),
      job({ company: 'C', status: 'applied', applied: '2026-12-01' }),
    ];
    const order = (sort: Parameters<typeof sortJobs>[1]) => sortJobs(jobs, sort).map((j) => j.company);

    it('keeps the last-updated order', () => {
      expect(order('updated')).toEqual(['A', 'B', 'C']);
    });

    it('sorts by applied date with undated jobs last', () => {
      expect(order('applied-desc')).toEqual(['C', 'A', 'B']);
      expect(order('applied-asc')).toEqual(['A', 'C', 'B']);
    });

    it('sorts by how far along each job is', () => {
      expect(order('status')).toEqual(['B', 'C', 'A']);
    });
  });

  describe('commute', () => {
    it('shows arrival times from the leave-home window', () => {
      expect(arrival(30, 50, '08:00', '09:00')).toBe('08:30–09:50');
      expect(arrival(null, 40, '08:00', '09:00')).toBe('08:40–09:40');
      expect(arrival(null, null, '08:00', '09:00')).toBeNull();
    });

    it('wraps past midnight', () => {
      expect(arrival(45, 60, '23:30', '23:45')).toBe('00:15–00:45');
    });

    it('shows durations', () => {
      expect(duration(15, 30)).toBe('15–30 min');
      expect(duration(20, 20)).toBe('20 min');
      expect(duration(null, 25)).toBe('25 min');
      expect(duration(null, null)).toBeNull();
    });
  });

  it('flags next steps that are overdue or soon', () => {
    const today = new Date(2026, 11, 7, 15, 30);
    expect(dueState('2026-12-06', today)).toBe('overdue');
    expect(dueState('2026-12-07', today)).toBe('soon');
    expect(dueState('2026-12-10', today)).toBe('soon');
    expect(dueState('2026-12-11', today)).toBeNull();
    expect(dueState(null, today)).toBeNull();
  });
});
