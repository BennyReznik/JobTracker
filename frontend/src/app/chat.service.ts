import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

/** What the server streams while the AI answers (see backend Ai/ChatStream.cs). */
export type ChatEvent =
  | { type: 'text'; value: string }
  | { type: 'tool'; name: string; label: string; changes: boolean }
  | { type: 'done'; sessionId: string | null }
  | { type: 'error'; message: string; code: 'not-installed' | 'not-signed-in' | 'failed' };

export interface ChatStatus {
  /** Claude Code was found on this computer. */
  available: boolean;
  inContainer: boolean;
}

@Injectable({ providedIn: 'root' })
export class ChatService {
  private readonly http = inject(HttpClient);

  status(): Promise<ChatStatus> {
    return firstValueFrom(this.http.get<ChatStatus>('/api/chat/status'));
  }

  /** Sends a message and yields the reply as it arrives. Abort the signal to stop it. */
  async *send(message: string, sessionId: string | null, signal?: AbortSignal): AsyncGenerator<ChatEvent> {
    const response = await fetch('/api/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ message, sessionId }),
      signal,
    });
    if (!response.ok || !response.body) {
      yield { type: 'error', message: `The chat failed (${response.status}). Try again.`, code: 'failed' };
      return;
    }
    yield* readEvents(response.body);
  }
}

/** Reads server-sent events ("data: {json}" blocks separated by a blank line). */
export async function* readEvents(body: ReadableStream<Uint8Array>): AsyncGenerator<ChatEvent> {
  const reader = body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';
  while (true) {
    const { value, done } = await reader.read();
    if (done) break;
    buffer += decoder.decode(value, { stream: true });
    let end: number;
    while ((end = buffer.indexOf('\n\n')) >= 0) {
      const block = buffer.slice(0, end);
      buffer = buffer.slice(end + 2);
      const data = block
        .split('\n')
        .filter((l) => l.startsWith('data:'))
        .map((l) => l.slice(5).trimStart())
        .join('\n');
      if (data) yield JSON.parse(data) as ChatEvent;
    }
  }
}
