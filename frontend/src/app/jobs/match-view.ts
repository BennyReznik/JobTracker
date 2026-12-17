import { Component, input } from '@angular/core';
import { JobMatch, matchLevel } from './match';

/** How well a job matches the resume: the percentage, which skills are in it, and how the other resumes do. Content: what to say without a posting. */
@Component({
  selector: 'app-match-view',
  template: `
    @let m = match();
    @if (m.percent !== null) {
      <div class="score">
        <span class="big" [class]="level(m.percent)">{{ m.percent }}%</span>
        <span>
          match with
          @if (m.resume) { <strong>{{ m.resume }}</strong>{{ m.sent ? ', the resume you sent' : '' }} } @else { your resume }
        </span>
      </div>
      <div class="bar" aria-hidden="true"><span [class]="level(m.percent)" [style.width.%]="m.percent"></span></div>
    } @else {
      <strong>
        @switch (m.why) {
          @case ('noResume') { Add your resume to see the match. }
          @case ('noDescription') { <ng-content /> }
          @default { No match percentage: the posting names too few skills to compare. }
        }
      </strong>
    }
    @if (m.resumes.length > 1) {
      <div class="skills resumes">
        <span class="dim">Your resumes</span>
        @for (r of m.resumes; track r.name) {
          <span class="skill" [class.used]="r.name === m.resume">{{ r.name }} <strong [class]="level(r.percent)">{{ r.percent }}%</strong></span>
        }
      </div>
    }
    @if (m.have.length) {
      <div class="skills">
        <span class="dim">In {{ m.resume ?? 'your resume' }}</span>
        @for (s of m.have; track s) { <span class="skill have">{{ s }}</span> }
      </div>
    }
    @if (m.missing.length) {
      <div class="skills">
        <span class="dim">Not in {{ m.resume ?? 'your resume' }}</span>
        @for (s of m.missing; track s) { <span class="skill">{{ s }}</span> }
      </div>
    }
    @if (m.percent !== null) {
      <p class="dim fine">An estimate from the skills and title. It doesn't look at years of experience or office days.</p>
    }
  `,
  styles: `
    :host { display: block; }
    .dim { color: var(--muted); font-size: 13.5px; }
    .score { display: flex; align-items: baseline; gap: 8px; }
    .big { font-size: 28px; font-weight: 700; line-height: 1.1; }
    .bar { height: 6px; border-radius: 3px; background: var(--border); margin-top: 8px; overflow: hidden; }
    .bar span { display: block; height: 100%; background: currentColor; border-radius: 3px; }
    .skills { display: flex; flex-wrap: wrap; align-items: center; gap: 5px; margin-top: 10px; }
    .skills .dim { margin-right: 3px; }
    .skill { padding: 1px 8px; border-radius: 999px; border: 1px dashed var(--border); font-size: 12.5px; color: var(--muted); }
    .skill.have { border: 1px solid var(--match-high); color: var(--match-high); }
    .resumes .skill { border-style: solid; overflow-wrap: anywhere; }
    .resumes .skill.used { border-color: var(--accent); color: inherit; }
    .fine { margin: 10px 0 0; font-size: 12.5px; }
  `,
})
export class MatchView {
  readonly match = input.required<JobMatch>();
  readonly level = matchLevel;
}
