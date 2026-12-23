import { ChangeDetectionStrategy, Component, DestroyRef, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { RouterLink } from '@angular/router';
import { ProjectAnswer } from '../../shared/models/assistant.models';
import { LoadState, withLoadState } from '../../shared/models/load-state';
import { AssistantService } from './assistant.service';

/** Answers a question from the project's work items and comments, with links to where the answer comes from. */
@Component({
  selector: 'app-ask-project',
  imports: [ReactiveFormsModule, MatButtonModule, MatFormFieldModule, MatInputModule, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h2 class="section-title">Ask about this project</h2>
    <form [formGroup]="form" (ngSubmit)="ask()">
      <mat-form-field appearance="outline" subscriptSizing="dynamic">
        <mat-label>Question</mat-label>
        <input matInput formControlName="question" maxlength="500" autocomplete="off" />
      </mat-form-field>
      <button mat-flat-button type="submit" [disabled]="form.invalid || state()?.status === 'loading'">Ask</button>
    </form>

    @if (state(); as state) {
      @switch (state.status) {
        @case ('loading') {
          <p class="muted" role="status">Looking for an answer. This can take a while on a local model.</p>
        }
        @case ('error') {
          <p class="form-error" role="alert">{{ state.message }}</p>
        }
        @case ('loaded') {
          @if (state.data.answer) {
            <div class="answer" role="status">
              <p>{{ state.data.answer }}</p>
              <ul>
                @for (source of state.data.sources; track source.number) {
                  <li>
                    [{{ source.number }}] <a class="row-link" [routerLink]="['/work-items', source.workItemId]">{{ source.title }}</a>
                    @if (source.isComment) {
                      <span class="muted"> (comment)</span>
                    }
                    @if (source.excerpt) {
                      <span class="excerpt muted">{{ source.excerpt }}</span>
                    }
                  </li>
                }
              </ul>
              <p class="muted">Written by an AI model. It can be wrong, so check the sources.</p>
            </div>
          } @else {
            <p class="muted" role="status">No answer found in this project's work items and comments.</p>
          }
        }
      }
    }
  `,
  styles: `
    :host { display: block; margin-bottom: 24px; }
    form { display: flex; align-items: center; gap: 12px; }
    mat-form-field { flex: 1; }
    p { font-size: 13px; margin: 12px 0 0; }
    .muted { color: var(--app-text-muted); }
    .answer { margin-top: 12px; padding: 12px 16px; border: 1px solid var(--app-border); border-radius: 6px; background: var(--app-surface-alt); }
    .answer > p:first-child { margin: 0; font-size: 14px; line-height: 1.5; white-space: pre-line; }
    ul { list-style: none; margin: 12px 0 0; padding: 0; display: grid; gap: 8px; font-size: 13px; }
    .excerpt { display: block; margin-top: 2px; }
  `,
})
export class AskProject {
  private readonly assistant = inject(AssistantService);
  private readonly destroyRef = inject(DestroyRef);

  readonly projectId = input.required<string>();

  protected readonly state = signal<LoadState<ProjectAnswer> | null>(null);
  protected readonly form = new FormGroup({
    question: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.minLength(3)] }),
  });

  protected ask(): void {
    const question = this.form.controls.question.value.trim();
    if (this.form.invalid || !question || this.state()?.status === 'loading') {
      return;
    }

    withLoadState(this.assistant.ask(this.projectId(), question))
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((state) => this.state.set(state));
  }
}
