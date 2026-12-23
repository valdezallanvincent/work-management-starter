# 0009. Add AI features that are optional and can run locally

Status: accepted

## Context

People create work items that already exist, and the answer to a question about a project is often
somewhere in its comments. A language model can help with both. But this repository is meant to be
cloned: it cannot require a paid account or a large download, and the text of work items should not
leave the computer unless somebody decides so. Models are also slow, sometimes away and sometimes wrong.

## Decision

- Two features: similar work items while typing a title, and questions about one project, answered from
  its own texts (retrieval-augmented generation).
- They are off by default, and nothing else depends on them.
- The model is any server with an OpenAI-compatible API, reached through `Microsoft.Extensions.AI`. The
  default settings are for Ollama on the same computer.
- Vectors are stored in SQL Server 2025, next to a copy of the texts. Messages keep the copy current.
- The model gets no tools, and an answer without a valid source is not shown.

## Alternatives considered

- **A hosted model by default.** Better answers and nothing to install, but it costs money and sends the
  texts to another company. The settings allow it.
- **A vector database** (Qdrant, Azure AI Search, pgvector). Faster with millions of texts and richer in
  search features. It is one more system to run, secure and back up, for a search that SQL Server does well
  enough at this size.
- **Making the vector while saving a work item.** New items could be found at once, but saving would be as
  slow as the model and would fail when it is away.
- **Vectors in the core's own tables.** No copies and no messages. The assistant would then depend on the
  core's tables and could not run as a service of its own.
- **An agent that can change things.** More impressive, but a sentence in a comment could then make it do
  something. That needs a confirmation for every change, and is a project of its own.
- **An AI framework** (Semantic Kernel, LangChain). Useful for many prompts, tools and steps. Here there is
  one prompt and one search.

## Consequences

- Answers can be wrong. The screen says so and links to the sources.
- The automated tests use fake models. They show that the code works, not that the answers are good. That
  depends on the model and on two distance limits. A test of its own checks it with a real model, see
  [assistant.md](../assistant.md#what-has-been-tested) for the results.
- Texts are stored twice, and the copy is a few seconds behind.
- A model with another vector size needs a migration.

## When to revisit

When questions about exact names or numbers find too little, combine the search with full-text search. When
a project has far more than a few thousand texts, add a vector index.
