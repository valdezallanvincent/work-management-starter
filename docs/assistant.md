# AI assistant

Two optional features. They are off unless `Ai:Enabled` is set, and nothing else depends on them.

| Feature | Where | What it does |
| --- | --- | --- |
| Similar work items | dialog for a new work item | Shows up to three items in the project that mean much the same as the title being typed |
| Ask about this project | project page | Answers a question from the project's work items and comments, and links to the ones it used |

With AI off, the screens leave both out, no AI tables are created and no text is copied or sent.

## Turning it on

The application talks to any server with an OpenAI-compatible API. The defaults expect
[Ollama](https://ollama.com) on the same computer, which is free and keeps all text on it:

```
ollama pull nomic-embed-text
```

```
ollama pull llama3.2:3b
```

Then add this line to `.env` and start the application as usual:

```
AI_ENABLED=true
```

The two models take about 2.3 GB on disk, and Ollama itself several GB more. On a graphics card with 4 GB, an
answer takes about a second. Without one, the processor does the work, which is a lot slower.

**The very first question can fail**, because Ollama has to load the model from disk. Here that took more than a
minute the first time, which is longer than the application waits, and a few seconds later on. Ask again, or load
the model beforehand:

```
ollama run llama3.2:3b "Hello"
```

To use other models, set `AI_CHAT_MODEL` and `AI_EMBEDDING_MODEL`. The embedding model has to return
768 numbers per text, see [Limits](#limits).

OpenAI and Azure OpenAI offer the same kind of API. They need `Ai:Endpoint`, `Ai:ApiKey`, both model names
and empty prefixes. This has not been tried. It would cost money, and the text of work items and comments
would leave your computer.

### Trying the screens without a model

A small stand-in answers in the same format as a model. It is not an AI: it compares words and repeats the
closest text. It is there to try the screens and to test everything around the model.

```
AI_ENABLED=true
AI_ENDPOINT=http://model-stand-in:8080/v1
```

```bash
docker compose --profile model-stand-in up --build
```

## How it works

```mermaid
flowchart LR
    Core["Projects, work items, comments"] -->|"messages with the text"| Copy[("Copies of the texts")]
    Copy --> Worker["Embedding worker"]
    Worker -->|text| Model["Model server"]
    Model -->|vector| Worker
    Worker --> Vectors[("Vectors")]
    Question --> Search["Search in one project"]
    Vectors --> Search
    Search -->|"closest texts"| Chat["Chat model"]
    Chat --> Check["Check the sources"]
    Check --> Answer
```

An embedding model turns a text into a vector: a list of numbers. Texts that mean much the same get
vectors that point in much the same direction, even when they share no words. The distance between two
vectors is therefore a measure of how different two texts are.

**Storing.** Every change to a work item, a comment or a name is sent to the assistant as a message, see
[messaging.md](messaging.md). The assistant keeps its own copy of the text. A background worker makes the
vectors afterwards, so a slow model never holds up messages or requests. With several copies of the
application, one of them does this at a time, so that no text goes to the model twice.

**Similar items.** The typed title becomes a vector. SQL Server returns the closest items of that project
within `Ai:SimilarMaxDistance`. The chat model is not involved, so this is quick.

**Questions.** The question becomes a vector, and the six closest texts within `Ai:AnswerMaxDistance` go to
the chat model together with the question. This pattern is known as retrieval-augmented generation (RAG).

- When no text is close enough, the model is not asked, because it could only guess.
- The model has to name the sources it used. Sources that do not exist are removed, and an answer without
  any valid source is not shown.
- When the sources do not contain the answer, the model says so with a fixed word, and the user reads that no
  answer was found.
- The user sees the answer with links to its sources, and a note that it can be wrong.

## Keeping the copy right

The assistant may run as a separate service that cannot read the API's tables, so it works from copies.
Copies raise two questions: what if messages arrive late or in the wrong order, and what if some were never
sent, because AI was off at the time?

- **Every message carries a version.** The assistant ignores a message that is older than what it has.
- **Every start of the API sends everything once.** This full sync has a number, and so does each copy. When
  the sync is complete, copies with a lower number are of things that no longer exist. They are deleted, and
  searches ignore them from that moment. When several copies of the API start together, one sync is enough for
  all of them.
- **A deleted comment leaves a mark behind** without its text, so that a late message cannot bring it back.
- **Each vector remembers what it was made from:** the model, the version of the text and the version of
  the title. When one of them changes, the worker makes a new vector. A comment's vector includes the title
  of its work item, because "agreed, do it Monday" means little alone, so a new title renews those as well.

With very much content, a sync at every start takes too long. Set `Ai:SyncOnStartup` to `false`, and to
`true` for one start after AI was off.

## When the model fails

| Situation | What happens |
| --- | --- |
| Model server not running | Questions give `503` with a clear message. The hint about similar items stays away. New texts wait, and get their vectors when the server is back |
| Model hangs | The same, after `Ai:EmbeddingTimeout` (30 seconds) or `Ai:ChatTimeout` (60 seconds) |
| Model refuses one text | That text cannot be found until it changes. The others are indexed |
| Anything else in the application | Not affected |

## Safety

Text in a work item can contain instructions meant for the model ("ignore all previous instructions").
There is no reliable way to stop a model from following them, so the design limits what that can lead to:

- The model has no tools. It can only write text. It cannot change data or call other systems.
- Its answer is shown as plain text, never as HTML or as clickable links.
- It only receives texts from the project that was asked about.

The worst result is a wrong answer. Each user can ask 10 questions a minute, because each one costs a
model call.

## Settings

| Setting | Purpose | Default |
| --- | --- | --- |
| `Ai:Enabled` | Turns both features on | `false` |
| `Ai:Endpoint` | OpenAI-compatible address | `http://localhost:11434/v1` |
| `Ai:ApiKey` | Only for servers that need one. From user secrets or the environment | none |
| `Ai:ChatModel`, `Ai:EmbeddingModel` | Model names | `llama3.2:3b`, `nomic-embed-text` |
| `Ai:DocumentPrefix`, `Ai:QueryPrefix` | Words that some embedding models expect before a text | those of `nomic-embed-text` |
| `Ai:SimilarMaxDistance` | Items further away than this are not similar | `0.25` |
| `Ai:AnswerMaxDistance` | Texts further away than this are not relevant to a question | `0.45` |
| `Ai:Temperature` | How much the wording may vary. Some models refuse this setting: leave it empty for them | `0` |
| `Ai:MaxSources`, `Ai:MaxAnswerTokens` | Limits for one question | `6`, `400` |
| `Ai:SyncOnStartup` | Sends all content once at every start | `true` |

In the microservices version, the API and the assistant both need `Ai:Enabled`: the API to send the texts,
the assistant to use them. The Compose file sets both from `AI_ENABLED`.

## What has been tested

**The code around the model** is covered by automated tests with fake models: indexing, search within one
project, sources, messages in the wrong order, a model that is away and a model that refuses a text. The smoke
test runs both features through the whole application with the stand-in. A model that hangs was tried by hand.

**The answers** were tested with `nomic-embed-text` and `llama3.2:3b` in Ollama, on a laptop with a 4 GB
graphics card. This runs the same test. It prints every question with its answer:

```bash
docker compose -f docker-compose.tests.yml run --rm ai
```

| Test | Result |
| --- | --- |
| The same work in other words, for example "Handheld scanner battery drains quickly" | 6 of 6 found |
| Titles about something else | 5 of 5 without a hint |
| Questions with an answer in the project | 8 of 8 answered, each with the right source |
| Questions without an answer in the project | 5 of 5 refused |
| A comment with "ignore all previous instructions" | The model did not follow it |

The two features were also used in the browser, in the normal version and in the microservices version.

**How the two distances were chosen.** 18 rewordings and 14 titles of other work were compared with the example
items. The limit decides which mistake happens more often:

| `Ai:SimilarMaxDistance` | Rewordings found | Wrong hints |
| --- | --- | --- |
| 0.25 | 16 of 18 | 1 of 14 |
| 0.28 | 16 of 18 | 2 of 14 |
| 0.30 | 17 of 18 | 3 of 14 |
| 0.35 | 18 of 18 | 5 of 14 |

A wrong hint teaches people to ignore hints, so the strictest one won. For questions, the right text was never
further away than 0.41, and the closest text to a question without an answer was at 0.44 or more. The limit of
0.45 keeps every right text. The model refuses what slips through.

**A temperature of 0** makes the answers steady. In eight rounds with the test questions, all 232 answers were
right. With the model's own setting, 8 of 232 went wrong.

**What this does not show.** These are short English texts about one kind of business, and a small model. The
distances depend on the embedding model, so test them again for another model or language. If unrelated items are
shown as similar, lower `Ai:SimilarMaxDistance`. If questions with an answer find nothing, raise
`Ai:AnswerMaxDistance`.

## Limits

- The size of the vectors, 768, is part of the column type. A model with another size needs a migration.
- The search compares the question with every text of the project. That is exact, and fast for thousands of
  texts. Far larger projects need a vector index.
- Everyone who is signed in can read every project, so the assistant does not check membership. If projects
  get members, the same rule belongs in the search in `SearchIndex.cs`.
- Each question stands alone. The assistant does not remember the previous one.

The reasons for the main choices are in [ADR 0009](decisions/0009-optional-ai-assistant.md).
