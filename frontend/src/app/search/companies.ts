import { Component, OnInit, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Modal } from '../modal';
import { SearchService, WatchedCompany, problemText } from './search.service';

/** "Websites": the companies whose job boards are read. Add one by its careers page or a link to one of its jobs. */
@Component({
  selector: 'app-companies',
  imports: [FormsModule, Modal],
  templateUrl: './companies.html',
  styleUrl: './companies.css',
})
export class Companies implements OnInit {
  private readonly api = inject(SearchService);

  readonly companies = input.required<WatchedCompany[]>();
  /** The list after adding or removing one. */
  readonly changed = output<WatchedCompany[]>();
  /** How often the boards are read was changed. */
  readonly hours = output<number>();
  readonly close = output<void>();

  link = '';
  readonly adding = signal(false);
  readonly error = signal<string | null>(null);
  readonly note = signal<string | null>(null);
  readonly checkEveryHours = signal(6);

  async ngOnInit(): Promise<void> {
    try {
      this.checkEveryHours.set((await this.api.getSettings()).checkEveryHours);
    } catch {
      // The usual hours stay shown.
    }
  }

  async watch(): Promise<void> {
    const link = this.link.trim();
    if (!link) return;
    this.adding.set(true);
    this.error.set(null);
    this.note.set(null);
    try {
      const { company, newJobs } = await this.api.watch(link);
      this.link = '';
      this.note.set(`Added ${company.name}: ${company.lastJobCount ?? 0} open jobs, ${newJobs} of them not in your tracker yet.`);
      this.changed.emit([...this.companies(), company].sort((a, b) => a.name.localeCompare(b.name)));
    } catch (e) {
      this.error.set(problemText(e, "Couldn't add that website. Check the link and try again."));
    } finally {
      this.adding.set(false);
    }
  }

  async unwatch(company: WatchedCompany): Promise<void> {
    if (!confirm(`Remove ${company.name}? Its jobs leave the job board; jobs in your tracker stay.`)) return;
    this.error.set(null);
    this.note.set(null);
    try {
      await this.api.unwatch(company.id);
      this.changed.emit(this.companies().filter((c) => c.id !== company.id));
    } catch (e) {
      this.error.set(problemText(e, "Couldn't remove it. Try again."));
    }
  }

  async saveHours(): Promise<void> {
    this.error.set(null);
    try {
      const settings = await this.api.getSettings();
      const saved = await this.api.saveSettings({ ...settings, checkEveryHours: this.checkEveryHours() });
      this.checkEveryHours.set(saved.checkEveryHours);
      this.note.set(`Saved: read every ${saved.checkEveryHours} hours.`);
      this.hours.emit(saved.checkEveryHours);
    } catch (e) {
      this.error.set(problemText(e, "Couldn't save that. Try again."));
    }
  }
}
