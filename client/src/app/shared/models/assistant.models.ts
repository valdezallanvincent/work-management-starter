import { WorkItemStatus } from './work-item.models';

export interface AssistantStatus {
  enabled: boolean;
}

export interface SimilarWorkItem {
  id: string;
  title: string;
  status: WorkItemStatus;
  assigneeName: string | null;
}

export interface ProjectAnswer {
  /** Null when the project's work items and comments do not contain an answer. */
  answer: string | null;
  sources: AnswerSource[];
}

export interface AnswerSource {
  /** The number the answer refers to, as in "[1]". */
  number: number;
  workItemId: string;
  title: string;
  isComment: boolean;
  excerpt: string;
}
