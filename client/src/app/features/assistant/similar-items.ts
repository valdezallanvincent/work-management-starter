import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { catchError, debounceTime, of, switchMap } from 'rxjs';
import { StatusBadge } from '../../shared/components/status-badge';
import { SimilarWorkItem } from '../../shared/models/assistant.models';
import { AssistantService } from './assistant.service';

const TYPING_PAUSE_MS = 500;
/** Shorter titles say too little to compare. */
const MIN_TITLE_LENGTH = 5;

/** Warns about likely duplicates while a title is typed. Shows nothing when there are none. */
@Component({
  selector: 'app-similar-items',
  imports: [StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div role="status">
      @if (matches().length > 0) {
        <div class="similar">
          <p>This may already exist in the project:</p>
          <ul>
            @for (item of matches(); track item.id) {
              <li>
                <!-- A new tab, because leaving the dialog would lose what was typed. -->
                <a class="row-link" [href]="'/work-items/' + item.id" target="_blank" rel="noopener">{{ item.title }}</a>
                <app-status-badge [value]="item.status" />
                <span>{{ item.assigneeName ?? 'Unassigned' }}</span>
              </li>
            }
          </ul>
        </div>
      }
    </div>
  `,
  styles: `
    .similar { padding: 10px 14px; margin-bottom: 16px; border: 1px solid var(--app-border); border-left: 3px solid var(--app-bar); background: var(--app-surface-alt); font-size: 13px; }
    p { margin: 0 0 6px; }
    ul { list-style: none; margin: 0; padding: 0; display: grid; gap: 6px; }
    li { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
    span { color: var(--app-text-muted); }
  `,
})
export class SimilarItems {
  private readonly assistant = inject(AssistantService);

  readonly projectId = input.required<string>();
  readonly title = input.required<string>();

  private readonly draft = computed(() => ({ projectId: this.projectId(), title: this.title().trim() }));

  protected readonly matches = toSignal(
    toObservable(this.draft).pipe(
      debounceTime(TYPING_PAUSE_MS),
      switchMap(({ projectId, title }) =>
        projectId && title.length >= MIN_TITLE_LENGTH
          ? // Only a hint, so a failure is not worth interrupting someone who is typing.
            this.assistant.similarWorkItems(projectId, title).pipe(catchError(() => of([])))
          : of([]),
      ),
    ),
    { initialValue: [] as SimilarWorkItem[] },
  );
}
