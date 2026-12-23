import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ProjectAnswer } from '../../shared/models/assistant.models';
import { AskProject } from './ask-project';

const QUESTIONS_URL = '/api/v1/assistant/projects/p1/questions';

describe('AskProject', () => {
  let fixture: ComponentFixture<AskProject>;
  let page: HTMLElement;
  let backend: HttpTestingController;

  beforeEach(async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    backend = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(AskProject);
    fixture.componentRef.setInput('projectId', 'p1');
    page = fixture.nativeElement as HTMLElement;
    await fixture.whenStable();
    backend.expectOne('/api/v1/assistant').flush({ enabled: true });
  });

  afterEach(() => backend.verify());

  async function ask(question: string): Promise<void> {
    const input = page.querySelector('input')!;
    input.value = question;
    input.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    page.querySelector('button')!.click();
    await fixture.whenStable();
  }

  async function answerWith(answer: ProjectAnswer): Promise<void> {
    backend.expectOne(QUESTIONS_URL).flush(answer);
    await fixture.whenStable();
  }

  it('shows the answer with links to its sources', async () => {
    await ask('  What is blocking the pilot? ');
    expect(page.querySelector('button')!.disabled).toBe(true);

    const request = backend.expectOne(QUESTIONS_URL);
    expect(request.request.body).toEqual({ question: 'What is blocking the pilot?' });
    request.flush({
      answer: 'A firmware update [2].',
      sources: [{ number: 2, workItemId: 'w1', title: 'Pilot new scanners', isComment: true, excerpt: 'Waiting for firmware' }],
    });
    await fixture.whenStable();

    expect(page.textContent).toContain('A firmware update [2].');
    expect(page.textContent).toContain('(comment)');
    expect(page.textContent).toContain('Waiting for firmware');
    expect(page.querySelector('li a')!.getAttribute('href')).toBe('/work-items/w1');
    expect(page.querySelector('button')!.disabled).toBe(false);
  });

  it('shows text from the model as text, never as HTML', async () => {
    await ask('Anything?');
    await answerWith({ answer: '<img src="x"> [1]', sources: [] });

    expect(page.querySelector('.answer img')).toBeNull();
    expect(page.querySelector('.answer')!.textContent).toContain('<img src="x">');
  });

  it('says so when there is no answer', async () => {
    await ask('What is the budget?');
    await answerWith({ answer: null, sources: [] });

    expect(page.textContent).toContain('No answer found');
  });

  it('explains a failure and lets the user ask again', async () => {
    await ask('What is blocking the pilot?');
    backend.expectOne(QUESTIONS_URL).flush(
      { detail: 'The assistant is not available right now. Try again later.' },
      { status: 503, statusText: 'Service Unavailable' },
    );
    await fixture.whenStable();

    expect(page.querySelector('[role=alert]')!.textContent).toContain('not available right now');
    expect(page.querySelector('button')!.disabled).toBe(false);
  });
});
