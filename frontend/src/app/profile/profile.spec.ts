import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Resume } from '../jobs/job.model';
import { JobService } from '../jobs/job.service';
import { Profile } from './profile';

describe('Profile', () => {
  let api: {
    getProfile: ReturnType<typeof vi.fn>;
    saveProfile: ReturnType<typeof vi.fn>;
    getResume: ReturnType<typeof vi.fn>;
    uploadResume: ReturnType<typeof vi.fn>;
    saveResumeText: ReturnType<typeof vi.fn>;
    deleteResume: ReturnType<typeof vi.fn>;
  };

  async function open(resume: Resume = { hasResume: false }): Promise<Profile> {
    api = {
      getProfile: vi.fn(async () => 'I live in Springfield.'),
      saveProfile: vi.fn(async () => undefined),
      getResume: vi.fn(async () => resume),
      uploadResume: vi.fn(),
      saveResumeText: vi.fn(),
      deleteResume: vi.fn(async () => undefined),
    };
    TestBed.configureTestingModule({ imports: [Profile], providers: [{ provide: JobService, useValue: api }] });
    const p = TestBed.createComponent(Profile).componentInstance;
    await p.ngOnInit();
    return p;
  }

  const fileEvent = (name: string) => {
    const input = document.createElement('input');
    Object.defineProperty(input, 'files', { value: [new File(['x'], name)] });
    return { target: input } as unknown as Event;
  };

  it('loads about-you and the resume', async () => {
    const p = await open({ hasResume: true, fileName: 'cv.pdf', words: 300, text: 'Dana' });
    expect(p.about).toBe('I live in Springfield.');
    expect(p.resume().fileName).toBe('cv.pdf');
  });

  it("shows the server's reason when a file can't be read", async () => {
    const p = await open();
    api.uploadResume.mockRejectedValueOnce(
      new HttpErrorResponse({ status: 400, error: { detail: "Old Word files (.doc) can't be read." } }),
    );
    await p.upload(fileEvent('cv.doc'));
    expect(p.error()).toBe("Old Word files (.doc) can't be read.");
    expect(p.busy()).toBe(false);
    expect(p.resume().hasResume).toBe(false);
  });

  it('shows the text after a successful upload', async () => {
    const p = await open();
    api.uploadResume.mockResolvedValueOnce({ hasResume: true, fileName: 'cv.pdf', words: 2, text: 'Dana Example' });
    await p.upload(fileEvent('cv.pdf'));
    expect(p.mode()).toBe('view');
    expect(p.error()).toBeNull();
  });

  it('keeps the file name when the text is edited', async () => {
    const p = await open({ hasResume: true, fileName: 'cv.pdf', words: 1, text: 'Dana' });
    api.saveResumeText.mockResolvedValueOnce({ hasResume: true, fileName: 'cv.pdf', words: 2, text: 'Dana Example' });
    p.startPaste();
    expect(p.draft).toBe('Dana');
    p.draft = 'Dana Example';
    await p.saveText();
    expect(api.saveResumeText).toHaveBeenCalledWith('Dana Example', 'cv.pdf');
    expect(p.mode()).toBe('view');
  });

  it('removes the resume only after confirming', async () => {
    const p = await open({ hasResume: true, fileName: 'cv.pdf', words: 1, text: 'Dana' });
    vi.spyOn(window, 'confirm').mockReturnValueOnce(false);
    await p.remove();
    expect(api.deleteResume).not.toHaveBeenCalled();

    vi.spyOn(window, 'confirm').mockReturnValueOnce(true);
    await p.remove();
    expect(api.deleteResume).toHaveBeenCalled();
    expect(p.resume().hasResume).toBe(false);
  });
});
