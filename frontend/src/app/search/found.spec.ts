import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Found } from './found';
import { FoundJob, SearchService, WatchedCompany } from './search.service';

const foundJob = (over: Partial<FoundJob> = {}): FoundJob => ({
  id: 'f1',
  company: 'Acme',
  role: 'Backend Engineer',
  location: 'Springfield',
  remote: null,
  url: 'https://jobs.lever.co/acme/f1',
  postedUtc: '2026-12-01T10:00:00Z',
  snippet: 'About the role.',
  foundUtc: '2026-12-02T10:00:00Z',
  ...over,
});

const company = (over: Partial<WatchedCompany> = {}): WatchedCompany => ({
  id: 'c1',
  name: 'Acme',
  boardLabel: 'Lever',
  careersUrl: 'https://jobs.lever.co/acme',
  lastCheckedUtc: '2026-12-02T10:00:00Z',
  lastError: null,
  lastJobCount: 12,
  ...over,
});

describe('Found', () => {
  let api: Record<string, ReturnType<typeof vi.fn>>;

  async function open(jobs: FoundJob[] = [foundJob()], companies: WatchedCompany[] = [company()]) {
    api = {
      found: vi.fn(async () => jobs),
      companies: vi.fn(async () => companies),
      getSettings: vi.fn(async () => ({ keywords: 'backend', locations: '', exclude: '', checkEveryHours: 6 })),
      saveSettings: vi.fn(async (s) => s),
      add: vi.fn(async () => ({})),
      skip: vi.fn(async () => ({})),
      watch: vi.fn(),
      unwatch: vi.fn(async () => undefined),
      check: vi.fn(async () => ({ companies: 1, newJobs: 0, failed: 0 })),
    };
    TestBed.configureTestingModule({ imports: [Found], providers: [{ provide: SearchService, useValue: api }] });
    const fixture = TestBed.createComponent(Found);
    const found = fixture.componentInstance;
    const counts: number[] = [];
    const changed = vi.fn();
    const fit: string[] = [];
    found.countChanged.subscribe((n) => counts.push(n));
    found.jobsChanged.subscribe(changed);
    found.checkFit.subscribe((t) => fit.push(t));
    await found.ngOnInit();
    fixture.detectChanges();
    return { found, fixture, counts, changed, fit };
  }

  it('lists the found jobs and says how many wait', async () => {
    const { found, fixture, counts } = await open([foundJob(), foundJob({ id: 'f2', role: 'Data Engineer', remote: true })]);
    expect(found.tab()).toBe('jobs');
    expect(counts).toEqual([2]);
    const text = (fixture.nativeElement as HTMLElement).textContent!;
    expect(text).toContain('Backend Engineer');
    expect(text).toContain('Data Engineer');
    expect(text).toContain('Remote');
  });

  it('opens on Watched companies when none is watched yet', async () => {
    const { found, fixture } = await open([], []);
    expect(found.tab()).toBe('companies');
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Greenhouse, Lever, Ashby or SmartRecruiters');
  });

  it('adds a job to the list and takes it out of the inbox', async () => {
    const { found, counts, changed } = await open();
    await found.add(found.jobs()[0]);
    expect(api['add']).toHaveBeenCalledWith('f1');
    expect(found.jobs()).toEqual([]);
    expect(counts.at(-1)).toBe(0);
    expect(changed).toHaveBeenCalled();
    expect(found.note()).toContain('as Wishlist');
  });

  it('skips a job only with a reason', async () => {
    const { found } = await open();
    const job = found.jobs()[0];
    found.startSkip(job);
    await found.skip(job, '  ');
    expect(api['skip']).not.toHaveBeenCalled();

    await found.skip(job, 'Too many office days');
    expect(api['skip']).toHaveBeenCalledWith('f1', 'Too many office days');
    expect(found.skipping()).toBeNull();
    expect(found.jobs()).toEqual([]);
  });

  it('hands a job to the chat to check the fit', async () => {
    const { found, fit } = await open();
    found.askFit(found.jobs()[0]);
    expect(fit[0]).toContain('Acme – Backend Engineer, https://jobs.lever.co/acme/f1');
  });

  it('watches a company from a link and shows the jobs found', async () => {
    const { found } = await open([], []);
    api['watch'].mockResolvedValue({ company: company(), newJobs: 1 });
    api['found'].mockResolvedValue([foundJob()]);
    found.companyInput = 'https://jobs.lever.co/acme';
    await found.watch();
    expect(api['watch']).toHaveBeenCalledWith('https://jobs.lever.co/acme');
    expect(found.companies().map((c) => c.name)).toEqual(['Acme']);
    expect(found.jobs().length).toBe(1);
    expect(found.note()).toContain('1 matching your search is in New jobs');
  });

  it("says why a link can't be watched", async () => {
    const { found } = await open([], []);
    api['watch'].mockRejectedValue(
      new HttpErrorResponse({ status: 400, error: { detail: "This careers page doesn't use a job board Job Tracker can read." } }),
    );
    found.companyInput = 'https://acme.example/careers';
    await found.watch();
    expect(found.error()).toContain("doesn't use a job board");
    expect(found.companyInput).toBe('https://acme.example/careers');
  });

  it('saves the search and checks the boards again', async () => {
    const { found } = await open();
    found.settings.locations = 'Springfield, remote';
    await found.saveSettings();
    expect(api['saveSettings']).toHaveBeenCalledWith(expect.objectContaining({ locations: 'Springfield, remote' }));
    expect(api['check']).toHaveBeenCalled();
    expect(found.settingsState()).toBe('saved');
  });
});
