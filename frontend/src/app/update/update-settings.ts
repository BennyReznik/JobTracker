import { Component, OnInit, inject, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Modal } from '../modal';
import { UpdateService, UpdateSettings as Settings, errorText } from './update.service';

/**
 * Settings of the downloaded program: where new versions go, and what happens to the old one after an update.
 * A web page can't see the computer's folders, so "Browse…" asks the program to open the system's folder window.
 */
@Component({
  selector: 'app-update-settings',
  imports: [FormsModule, Modal],
  templateUrl: './update-settings.html',
  styleUrl: './update-settings.css',
})
export class UpdateSettings implements OnInit {
  private readonly api = inject(UpdateService);

  readonly close = output<void>();

  readonly settings = signal<Settings | null>(null);
  folder = '';
  removeOld = true;
  readonly result = signal('');
  readonly picking = signal(false);

  async ngOnInit(): Promise<void> {
    try {
      const s = await this.api.getSettings();
      this.settings.set(s);
      this.folder = s.folder ?? '';
      this.removeOld = s.removeOld;
    } catch {
      this.result.set("Couldn't load the settings.");
    }
  }

  async browse(): Promise<void> {
    this.picking.set(true);
    this.result.set('Choose a folder in the window that opened.');
    try {
      const picked = await this.api.pickFolder(this.folder.trim() || null);
      if (picked) this.folder = picked;
      this.result.set(picked ? 'Press Save to keep it.' : '');
    } catch (e) {
      this.result.set(errorText(e, "The folder window didn't open. Type the folder's path instead."));
    } finally {
      this.picking.set(false);
    }
  }

  async save(): Promise<void> {
    try {
      await this.api.saveSettings(this.folder.trim() || null, this.removeOld);
      this.result.set('Saved.');
    } catch (e) {
      this.result.set(errorText(e));
    }
  }
}
