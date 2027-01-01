import { arrival, daysWithoutResponse, dueState, duration, filterJobs, groupJobs, sortJobs, waitingDays } from './job-display';
import { STATUSES } from './job.model';
import { job } from './testing';

describe('job display', () => {
  const names = (list: { company: string }[]) => list.map((j) => j.company);

  it('searches company, role, location and notes, ignoring case', () => {
    const jobs = [job({ company: 'Northwind', location: 'Springfield' }), job({ company: 'Contoso', notes: 'Kubernetes and Go' })];
    expect(names(filterJobs(jobs, 'springfield'))).toEqual(['Northwind']);
    expect(names(filterJobs(jobs, ' KUBERNETES '))).toEqual(['Contoso']);
    expect(names(filterJobs(jobs, ' '))).toEqual(['Northwind', 'Contoso']);
  });

  describe('the groups', () => {
    const today = new Date('2026-12-22T15:00:00');

    it('have every job once, whatever its status', () => {
      const jobs = STATUSES.map((s) => job({ company: s.label, status: s.value }));
      const groups = groupJobs(jobs, {}, today);
      expect(names(groups.needsYou)).toEqual(['Offer']);
      expect(names(groups.inProgress)).toEqual(['Applied', 'Interviewing']);
      expect(names(groups.saved)).toEqual(['Wishlist']);
      expect(names(groups.closed)).toEqual(['Rejected', 'Withdrawn', 'Skipped', 'No response']);
    });

    it('put what is due under "Needs you", but nothing that is closed', () => {
      const jobs = [
        job({ company: 'Reminder' }),
        job({ company: 'Call tomorrow', status: 'interviewing', nextDate: '2026-12-23' }),
        job({ company: 'Apply by yesterday', status: 'wishlist', nextDate: '2026-12-21' }),
        job({ company: 'Call next month', status: 'interviewing', nextDate: '2027-01-20' }),
        job({ company: 'Rejected', status: 'rejected', nextDate: '2026-12-22' }),
      ];
      const groups = groupJobs(jobs, { Reminder: 20 }, today);
      expect(names(groups.needsYou)).toEqual(['Reminder', 'Call tomorrow', 'Apply by yesterday']);
      expect(names(groups.inProgress)).toEqual(['Call next month']);
      expect(names(groups.closed)).toEqual(['Rejected']);
    });

    it('count the days an application has waited', () => {
      expect(waitingDays(job({ applied: '2026-12-01' }), today)).toBe(21);
      expect(waitingDays(job({ applied: '2026-12-22' }), today)).toBe(0);
      expect(waitingDays(job({ applied: null }), today)).toBeNull();
      expect(waitingDays(job({ applied: '2026-12-01', status: 'interviewing' }), today)).toBeNull();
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

  describe('the reminder about jobs without a response', () => {
    const today = new Date('2026-12-22T15:00:00');
    const days = (over: Parameters<typeof job>[0], after = 14) => daysWithoutResponse(job({ applied: '2026-12-01', ...over }), after, today);

    it('comes once the chosen number of days has passed', () => {
      expect(days({})).toBe(21);
      expect(days({ applied: '2026-12-08' })).toBe(14);
      expect(days({ applied: '2026-12-09' })).toBeNull();
      expect(days({ applied: '2026-12-09' }, 7)).toBe(13);
      expect(days({}, 0)).toBeNull();
    });

    it('is only for jobs still waiting for an answer', () => {
      expect(days({ status: 'interviewing' })).toBeNull();
      expect(days({ status: 'rejected' })).toBeNull();
      expect(days({ status: 'wishlist' })).toBeNull();
      expect(days({ applied: null })).toBeNull();
    });

    it('waits while a next step is planned, and comes once its date has passed', () => {
      expect(days({ nextDate: '2026-12-22' })).toBeNull();
      expect(days({ nextDate: '2027-01-05' })).toBeNull();
      expect(days({ nextDate: '2026-12-21' })).toBe(21);
    });

    it('starts again from "Remind me later", but still tells how long ago you applied', () => {
      expect(days({ remindFrom: '2026-12-10' })).toBeNull();
      expect(days({ remindFrom: '2026-12-08' })).toBe(21);
      // Applied again since then: that date counts.
      expect(days({ applied: '2026-12-20', remindFrom: '2026-12-01' })).toBeNull();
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
