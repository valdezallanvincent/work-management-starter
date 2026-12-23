// This is NOT an AI model. It answers in the same format as one, so that the AI screens, the indexing and
// the error handling can be tried and tested without downloading a model of several gigabytes. It only
// compares words: it finds texts that share words with yours, and "answers" by repeating the best match.
// It says nothing about how good the answers of a real model are.
import { createServer } from 'node:http';

const PORT = 8080;
const COMMON_WORDS = new Set(
  'a an and any are as at be been by can did do does for from has have how in into is it its more need new not of on or our that the their there this to was we were what when where which who why will with you'.split(' '),
);

/** Lower case, without common words, and without a plural "s", so that "scanners" matches "scanner". */
function words(text) {
  return (text.toLowerCase().match(/[\p{L}\p{N}]+/gu) ?? [])
    .filter((word) => !COMMON_WORDS.has(word))
    .map((word) => (word.length > 3 ? word.replace(/s$/, '') : word));
}

/**
 * One position in the vector per word. Position 0 is the same for every text. It brings the distances
 * into the range of real models: about 0.6 for unrelated texts and below 0.3 for near duplicates.
 */
function toVector(text, dimensions) {
  const vector = new Array(dimensions).fill(0);
  const unique = new Set(words(text.replace(/^search_(document|query): /, '')));
  for (const word of unique) {
    let hash = 17;
    for (const char of word) {
      hash = (hash * 31 + char.codePointAt(0)) % 2147483647;
    }
    vector[1 + (hash % (dimensions - 1))] = Math.sqrt(0.6 / unique.size);
  }
  vector[0] = Math.sqrt(0.4);
  return vector;
}

/** Reads the sources from the prompt that AssistantService writes, and repeats the closest one. */
function toAnswer(prompt) {
  const [, sources, question] = prompt.match(/^Sources:\n(.*)\n\nQuestion: (.*)$/s) ?? [];
  if (!sources) {
    return 'NOT_FOUND';
  }

  const asked = new Set(words(question));
  const best = JSON.parse(sources)
    .map((source) => ({ ...source, shared: new Set(words(`${source.workItem} ${source.text ?? ''}`).filter((word) => asked.has(word))).size }))
    .sort((a, b) => b.shared - a.shared)[0];
  return best.shared === 0
    ? 'NOT_FOUND'
    : `(Stand-in, not an AI answer) The closest text is: "${best.text ?? best.workItem}" [${best.number}]`;
}

const routes = {
  'POST /v1/embeddings': ({ model, input, dimensions = 768, encoding_format: format }) => ({
    object: 'list',
    model,
    data: [input].flat().map((text, index) => {
      const vector = toVector(text, dimensions);
      return { object: 'embedding', index, embedding: format === 'base64' ? Buffer.from(Float32Array.from(vector).buffer).toString('base64') : vector };
    }),
    usage: { prompt_tokens: 0, total_tokens: 0 },
  }),
  'POST /v1/chat/completions': ({ model, messages }) => {
    const { content } = messages.findLast((message) => message.role === 'user');
    const prompt = typeof content === 'string' ? content : content.map((part) => part.text ?? '').join('');
    return {
      id: 'stand-in',
      object: 'chat.completion',
      created: Math.floor(Date.now() / 1000),
      model,
      choices: [{ index: 0, finish_reason: 'stop', message: { role: 'assistant', content: toAnswer(prompt) } }],
      usage: { prompt_tokens: 0, completion_tokens: 0, total_tokens: 0 },
    };
  },
};

createServer(async (request, response) => {
  const route = routes[`${request.method} ${request.url}`];
  try {
    const chunks = await Array.fromAsync(request);
    const body = route ? route(JSON.parse(Buffer.concat(chunks).toString())) : { error: { message: 'Not found' } };
    response.writeHead(route ? 200 : 404, { 'Content-Type': 'application/json' }).end(JSON.stringify(body));
  } catch (error) {
    response.writeHead(400, { 'Content-Type': 'application/json' }).end(JSON.stringify({ error: { message: error.message } }));
  }
}).listen(PORT, () => console.log(`Stand-in for an AI model (not a real one) on port ${PORT}`));

process.on('SIGTERM', () => process.exit(0));
