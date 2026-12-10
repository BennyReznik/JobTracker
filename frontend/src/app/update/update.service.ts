import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

/** How the in-app update is going (see Hosting/Updater.cs). */
export interface UpdateStatus {
  state: 'idle' | 'downloading' | 'checking' | 'unzipping' | 'starting' | 'failed';
  percent: number;
  error?: string | null;
  folder?: string | null;
}

/** Where new versions go, and what happens to the old one; plus what the settings window says about this copy. */
export interface UpdateSettings {
  folder: string | null;
  removeOld: boolean;
  defaultFolder: string;
  updateFolder: string;
  removeLabel: string;
  canPick: boolean;
  version: string;
  appFolder: string;
  dataDirectory: string;
}

/** The error the program sent back, or a fallback when it didn't answer. */
export function errorText(e: unknown, fallback = 'Job Tracker is not responding.'): string {
  return e instanceof HttpErrorResponse && typeof e.error?.error === 'string' ? e.error.error : fallback;
}

/** The downloaded program's in-app update and its settings. */
@Injectable({ providedIn: 'root' })
export class UpdateService {
  private readonly http = inject(HttpClient);

  /** Starts the update in the program; throws with the reason if it can't. */
  install(): Promise<void> {
    return firstValueFrom(this.http.post<unknown>('/api/update/install', null)).then(() => undefined);
  }

  /** How it's going, or null once this version has stopped. */
  status(): Promise<UpdateStatus | null> {
    return firstValueFrom(this.http.get<UpdateStatus>('/api/update/status')).catch(() => null);
  }

  /** The version that answers at this address, or null while none does. */
  runningVersion(): Promise<string | null> {
    return firstValueFrom(this.http.get<{ version?: string }>('/api/app'))
      .then((a) => a.version ?? null)
      .catch(() => null);
  }

  getSettings(): Promise<UpdateSettings> {
    return firstValueFrom(this.http.get<UpdateSettings>('/api/update/settings'));
  }

  saveSettings(folder: string | null, removeOld: boolean): Promise<void> {
    return firstValueFrom(this.http.put<unknown>('/api/update/settings', { folder, removeOld })).then(() => undefined);
  }

  /** Opens the system's folder window; the chosen folder, or null when it was closed without choosing. */
  pickFolder(start: string | null): Promise<string | null> {
    return firstValueFrom(
      this.http.post<{ folder: string }>('/api/update/pick-folder', { start }, { observe: 'response' }),
    ).then((r) => (r.status === 200 ? (r.body?.folder ?? null) : null));
  }
}
