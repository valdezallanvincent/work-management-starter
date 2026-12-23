import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { Observable, catchError, map, of } from 'rxjs';
import { AssistantStatus, ProjectAnswer, SimilarWorkItem } from '../../shared/models/assistant.models';

/** The AI features. They are optional, so everything that uses them checks `enabled` first. */
@Injectable({ providedIn: 'root' })
export class AssistantService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = '/api/v1/assistant';

  /** Asked once per session. False until the answer is in, and when the request fails. */
  readonly enabled = toSignal(
    this.http.get<AssistantStatus>(this.baseUrl).pipe(
      map((status) => status.enabled),
      catchError(() => of(false)),
    ),
    { initialValue: false },
  );

  similarWorkItems(projectId: string, title: string): Observable<SimilarWorkItem[]> {
    return this.http.post<SimilarWorkItem[]>(`${this.baseUrl}/similar-work-items`, { projectId, title });
  }

  ask(projectId: string, question: string): Observable<ProjectAnswer> {
    return this.http.post<ProjectAnswer>(`${this.baseUrl}/projects/${projectId}/questions`, { question });
  }
}
