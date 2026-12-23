import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ProjectDetailsPage } from './project-details-page';

const project = { id: 'p1', key: 'WMS', name: 'Scanner rollout', status: 'Active', ownerName: 'Dana', workItemCountsByStatus: {} };

describe('ProjectDetailsPage', () => {
  /** Opens the page and answers the question whether AI is on. */
  async function open(answerStatus: (request: TestRequest) => void): Promise<HTMLElement> {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    const backend = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(ProjectDetailsPage);
    fixture.componentRef.setInput('id', 'p1');
    fixture.detectChanges();
    answerStatus(backend.expectOne('/api/v1/assistant'));
    backend.expectOne('/api/v1/projects/p1').flush(project);
    backend.expectOne((r) => r.url === '/api/v1/work-items').flush({ items: [], page: 1, pageSize: 10, totalCount: 0, totalPages: 0 });
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }

  it('offers to answer questions when AI is on', async () => {
    const page = await open((status) => status.flush({ enabled: true }));
    expect(page.querySelector('app-ask-project')).not.toBeNull();
  });

  it('shows the project without it when AI is off', async () => {
    const page = await open((status) => status.flush({ enabled: false }));
    expect(page.querySelector('app-ask-project')).toBeNull();
    expect(page.textContent).toContain('Scanner rollout');
  });

  it('shows the project without it when the assistant cannot be reached', async () => {
    const page = await open((status) => status.flush(null, { status: 502, statusText: 'Bad Gateway' }));
    expect(page.querySelector('app-ask-project')).toBeNull();
    expect(page.textContent).toContain('Scanner rollout');
  });
});
