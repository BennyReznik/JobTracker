import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { JobDialog } from './job-dialog';
import { Job } from './job.model';
import { JobService } from './job.service';
import { FakeJobService, job, resume } from './testing';

describe('JobDialog', () => {
  let api: FakeJobService;
  let events: { saved: Job[]; changed: Job[]; deleted: string[]; closed: number };

  /** Opens the window for this job (or a new one). */
  function open(editing: Job | null = null): JobDialog {
    api = new FakeJobService();
    TestBed.configureTestingModule({ imports: [JobDialog], providers: [{ provide: JobService, useValue: api }] });
    const fixture = TestBed.createComponent(JobDialog);
    fixture.componentRef.setInput('job', editing);
    const dialog = fixture.componentInstance;
    events = { saved: [], changed: [], deleted: [], closed: 0 };
    dialog.saved.subscribe((j) => events.saved.push(j));
    dialog.changedElsewhere.subscribe((j) => events.changed.push(j));
    dialog.deleted.subscribe((id) => events.deleted.push(id));
    dialog.close.subscribe(() => events.closed++);
    dialog.ngOnInit();
    return dialog;
  }

  it('closes with the button at the top right, without saving', () => {
    api = new FakeJobService();
    TestBed.configureTestingModule({ imports: [JobDialog], providers: [{ provide: JobService, useValue: api }] });
    const fixture = TestBed.createComponent(JobDialog);
    fixture.componentRef.setInput('job', job({ company: 'Acme' }));
    let closed = 0;
    fixture.componentInstance.close.subscribe(() => closed++);
    fixture.detectChanges();

    (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('header button')!.click();

    expect(closed).toBe(1);
    expect(api.update).not.toHaveBeenCalled();
  });

  describe('leaving with unsaved edits', () => {
    const ask = vi.fn();
    beforeEach(() => {
      ask.mockReset();
      vi.stubGlobal('confirm', ask);
    });
    afterEach(() => vi.unstubAllGlobals());

    it('closes without a question when nothing changed', () => {
      const dialog = open(job({ company: 'Acme', carMin: 20 }));
      dialog.dismiss();
      expect(ask).not.toHaveBeenCalled();
      expect(events.closed).toBe(1);
    });

    it('asks first, and stays open with the edits when the answer is no', () => {
      const dialog = open(job({ company: 'Acme' }));
      dialog.form.notes = 'Call on Monday';
      ask.mockReturnValueOnce(false);
      dialog.dismiss();
      expect(events.closed).toBe(0);
      expect(dialog.form.notes).toBe('Call on Monday');

      ask.mockReturnValueOnce(true);
      dialog.dismiss();
      expect(events.closed).toBe(1);
    });

    it('asks about a pasted posting too', () => {
      const dialog = open();
      dialog.postingText = 'We need C#.';
      ask.mockReturnValue(false);
      dialog.dismiss();
      expect(events.closed).toBe(0);
    });

    it('asks only about what is still unsaved after a partly failed save', async () => {
      const dialog = open();
      dialog.form.company = 'Acme';
      dialog.postingText = 'We need C#.';
      api.savePosting.mockRejectedValueOnce(new Error('offline'));
      await dialog.save();
      dialog.postingText = '';
      dialog.dismiss();
      expect(ask).not.toHaveBeenCalled();
      expect(events.closed).toBe(1);
    });
  });

  describe('saving', () => {
    it('trims text and sends empty fields as null', async () => {
      const dialog = open();
      dialog.form = {
        ...dialog.form,
        company: '  Fabrikam ',
        role: ' Senior Platform Engineer ',
        location: '   ',
        notes: ' Hybrid ',
        carMin: '' as unknown as number,
        carMax: '45' as unknown as number,
      };
      await dialog.save();

      expect(api.saved[0]).toMatchObject({
        company: 'Fabrikam',
        role: 'Senior Platform Engineer',
        location: null,
        notes: 'Hybrid',
        carMin: null,
        carMax: 45,
      });
      expect(events.saved[0].company).toBe('Fabrikam');
      expect(events.closed).toBe(1);
    });

    it('does nothing without a company or role', async () => {
      const dialog = open();
      await dialog.save();
      expect(api.create).not.toHaveBeenCalled();
      expect(events.closed).toBe(0);
    });

    it('shows an error when saving fails and stays open', async () => {
      const dialog = open();
      api.create.mockRejectedValueOnce(new Error('offline'));
      dialog.form.company = 'Acme';
      await dialog.save();
      expect(dialog.error()).toContain('Saving failed');
      expect(events.closed).toBe(0);
    });

    it("shows the server's reason when a field is wrong", async () => {
      const dialog = open();
      api.create.mockRejectedValueOnce(
        new HttpErrorResponse({
          status: 400,
          error: { errors: { carMax: ['Car max (20 min) is less than car min (45 min).'] } },
        }),
      );
      dialog.form.company = 'Acme';
      await dialog.save();
      expect(dialog.error()).toBe('Car max (20 min) is less than car min (45 min).');
      expect(events.closed).toBe(0);
    });

    it('updates an existing job, sending the version the window opened', async () => {
      const dialog = open(job({ company: 'Acme', status: 'applied' }));
      dialog.form.status = 'interviewing';
      await dialog.save();
      // The server can refuse if the job changed meanwhile.
      expect(api.update).toHaveBeenCalledWith('Acme', expect.objectContaining({ status: 'interviewing' }), '2026-12-01T10:00:00Z');
      expect(events.saved[0].status).toBe('interviewing');
    });

    it('deletes the job after asking', async () => {
      const dialog = open(job({ company: 'Acme' }));
      vi.stubGlobal('confirm', () => true);
      try {
        await dialog.remove();
      } finally {
        vi.unstubAllGlobals();
      }
      expect(api.remove).toHaveBeenCalledWith('Acme');
      expect(events.deleted).toEqual(['Acme']);
      expect(events.closed).toBe(1);
    });
  });

  describe('the resume sent', () => {
    it('is picked from the saved ones and saved with the job', async () => {
      const dialog = open(job({ company: 'Acme' }));
      api.resumes = [resume('Backend'), resume('Full stack')];
      dialog.ngOnInit();
      await vi.waitFor(() => expect(dialog.resumes()).toEqual(['Backend', 'Full stack']));
      dialog.form.resume = 'Full stack';
      await dialog.save();
      expect(api.saved[0].resume).toBe('Full stack');
    });

    it('is kept by a save when that resume was removed since', async () => {
      const dialog = open(job({ company: 'Acme', resume: 'Old one' }));
      await dialog.save();
      expect(api.saved[0].resume).toBe('Old one');
    });
  });

  describe('the posting', () => {
    it('is loaded with the job, and saved only when it changed', async () => {
      const dialog = open(job({ company: 'Acme' }));
      api.posting = { ...api.posting, text: 'We need C#.' };
      dialog.ngOnInit();
      await vi.waitFor(() => expect(dialog.postingText).toBe('We need C#.'));
      await dialog.save();
      expect(api.savePosting).not.toHaveBeenCalled();

      dialog.postingText = 'We need Go.';
      await dialog.save();
      expect(api.savePosting).toHaveBeenCalledWith('Acme', 'We need Go.');
    });

    it('is saved with a new job; failing that, the job is not added twice', async () => {
      const dialog = open();
      dialog.form.company = 'Acme';
      dialog.postingText = ' We need C#. ';
      api.savePosting.mockRejectedValueOnce(new Error('offline'));
      await dialog.save();
      expect(dialog.error()).toContain('The job was saved');
      expect(events.closed).toBe(0);

      await dialog.save();
      expect(api.create).toHaveBeenCalledTimes(1);
      expect(api.savePosting).toHaveBeenLastCalledWith('new', 'We need C#.');
      expect(events.closed).toBe(1);
    });
  });

  describe('when the AI app changed the job after the window opened', () => {
    const byAi = job({ company: 'Acme', status: 'interviewing', notes: 'Call on Monday', updatedUtc: '2026-12-06T09:00:00Z' });

    async function saveStale(): Promise<JobDialog> {
      const dialog = open(job({ company: 'Acme', status: 'applied' }));
      api.update.mockRejectedValueOnce(new HttpErrorResponse({ status: 409, error: byAi }));
      dialog.form.status = 'rejected';
      await dialog.save();
      return dialog;
    }

    it('stays open with the edits, and passes on the newer version for the list', async () => {
      const dialog = await saveStale();
      expect(events.closed).toBe(0);
      expect(dialog.conflict()).toEqual(byAi);
      expect(dialog.form.status).toBe('rejected');
      expect(events.changed).toEqual([byAi]);
      expect(dialog.error()).toBeNull();
    });

    it('"Load the latest" replaces the edits with the newer version', async () => {
      const dialog = await saveStale();
      dialog.loadLatest();
      expect(dialog.conflict()).toBeNull();
      expect(dialog.form.status).toBe('interviewing');
      expect(dialog.form.notes).toBe('Call on Monday');
      expect(events.closed).toBe(0);
    });

    it('"Save mine anyway" saves the edits over the newer version', async () => {
      const dialog = await saveStale();
      await dialog.saveMineAnyway();
      expect(api.update).toHaveBeenLastCalledWith('Acme', expect.objectContaining({ status: 'rejected' }), '2026-12-06T09:00:00Z');
      expect(events.saved[0].status).toBe('rejected');
      expect(dialog.conflict()).toBeNull();
      expect(events.closed).toBe(1);
    });
  });
});
