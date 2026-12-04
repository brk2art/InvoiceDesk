## Step 0 – Tokens and embeddings

**The idea in my words:**
An embedding is an arrow of numbers; similar meaning = similar direction. Cosine measures the direction
(1 same, 0 unrelated, -1 opposite) and ignores length.

**What I built:** labs/Step0.Tokens
- Cosine by hand, compared with TensorPrimitives.CosineSimilarity.
- Real embeddings through IEmbeddingGenerator (my first MEAI contract), Ollama + nomic-embed-text behind it.
- An 8×8 similarity table (+ one Turkish sentence), measured with my own Cosine.
- Token counts per language with Microsoft.ML.Tokenizers (GPT-4o's tokenizer).

**Numbers:**
- Cosine: mine 0.9925833 = library 0.9925833.
- nomic-embed-text: 768 numbers per sentence.
- Same meaning (English): 0.70–0.88. Unrelated: 0.35–0.45, not 0.
- Turkish vs the same meaning in English: 0.52. Turkish vs "The truck left Ankara": 0.47.
- Tokens, same sentence: English 12, German 15, Turkish 16 (+33%).

**What I learned:**
- Ranking matters more than the raw score. Any threshold ("accept above 0.6") must be measured per model.
- nomic-embed-text matches surface (numbers, place names), not meaning, outside English.
  Multilingual data needs a multilingual embedding model: change the model name, re-run the table.
- Contracts over providers: switching the model is one string, because my code only knows IEmbeddingGenerator.
- Turkish suffixes become separate tokens (tarih|inden, yapıl|malıdır), so the same text costs more
  and takes more of the model's context. Numbers are cut into small tokens too.

**Gotchas:**
- Floats aren't exact (-1.0000001). Compare with a tolerance, never ==.
- A zero vector gives NaN (0/0). Return 0 instead, or a search later sorts garbage.
- Interpolating an array prints System.String[]: arrays don't override ToString().
- C#: using directives come before any statement in the file.

**Answer without notes:**

1. Why isn't text length the same as cost?
You pay per token, and a token is a piece of text (a word or part of a word), not a character.
How many tokens a text becomes depends on the language and the content: English ~4 chars per token,
Turkish fewer, because suffixes become separate tokens. Same sentence: English 12, Turkish 16.

2. Why do two sentences with different words end up close together?
The embedding model learned from huge amounts of text to turn meaning into an arrow of numbers.
Sentences with the same meaning point the same way, and cosine measures that angle, not the words:
"Payment due in 30 days" vs "Pay within thirty days" = 0.88. Only for languages the model knows
well: the same meaning in Turkish scored 0.52.

## Step 1 – Talk to a model

**The idea in my words:**
Every AI SDK ends up sending one HTTP request: JSON in (model + messages), JSON out (answer + usage).
IChatClient hides that request behind one contract, so the provider can change without my code changing.
Around it I can stack middleware (DelegatingChatClient), like ASP.NET Core: my rules run before the model.

**What I built:**
- labs/Step1.RawHttp – a chat completion by hand with HttpClient, reading the JSON with JsonDocument.
- labs/Step1.ChatClient – the same call through IChatClient, plus streaming with await foreach.
- labs/Step1.Pipeline – my own middleware: TimingChatClient and TokenBudgetChatClient, stacked with ChatClientBuilder.

**Numbers:**
- llama3.2, one invoice (~280 characters): 136 input tokens, 27–39 output tokens.
- temperature 0, three runs: run 1 = 39 tokens, runs 2–3 = 36 tokens; runs 2–3 had cached_tokens 135.
- Budget estimate (GPT-4o tokenizer) ~111 tokens vs 136 real (llama3.2 + chat template).
- First call after idle: 14,615 ms (cold start: the model loads into memory).

**What I learned:**
- Same prompt, same model, two runs: different wording, different facts (due date vs invoice date),
  different cost (27 vs 32 output tokens). Models aren't deterministic by default.
- temperature 0 = much more stable, not guaranteed identical: run 1 differed from runs 2–3, because a
  cached prompt takes a slightly different path. One run is never proof; test with evals.
- prompt_tokens 136 for ~280 characters: the chat template's hidden markers cost tokens too,
  and each model has its own tokenizer.
- Prompt caching: only the START of the prompt is cached; cached input is cheaper and faster on cloud
  providers. Put fixed instructions first, the changing data (the invoice) last.
- finish_reason "length" = the answer was cut off. Check it in code.
- Streaming: each piece is about one token; usage arrives with the last piece.
- Pipeline order: the first .Use() is the outermost layer: first in, last out.
- A refused request never reaches the model: 0 tokens spent. The app owns the policy, not the prompt.
- A budget built on an estimated count needs a margin (estimate 111, real 136).
- Never judge speed by the first call: warm up, then measure several calls.

**Gotchas:**
- JsonElement.GetString() throws if the value isn't a string; ToString() never does. Reading data from
  outside: fail loudly, use GetString().
- DelegatingChatClient forwards what I don't override: my budget doesn't check streaming calls.
- Code after "await base..." doesn't run when an inner layer throws: log in try/finally.

**Answer without notes:**

1. What does IChatClient hide from you, and what can't it hide?
It hides HOW I talk to a model: the HTTP call, the endpoint, auth, the JSON shapes
(choices[0].message.content → response.Text), the streaming format. Even a different API:
OllamaApiClient doesn't use /v1/chat/completions at all. So switching provider is one line.
It can't hide the MODEL: non-determinism (different wording at temperature 0), cost (tokens differ
per model, tokenizer and language), quality and capabilities (tools, JSON, images), limits
(context size, finish_reason "length"). Provider-only features need RawRepresentation, which
ties me to that provider again.

2. Why does the order of the layers matter?
Each layer only sees what the layers outside it let through. A budget outside the timing layer would
refuse before timing even starts; a cache outside the budget returns cached answers without spending
anything. Usual order, outside in: logging → telemetry → cache → limits → the model.

## Step 2 – Typed results, checked by C#

**The idea in my words:**
The model will fill a C# record, but C# decides whether to trust it. The rules are plain domain code:
lines = quantity × price, lines add up to net, net × rate = VAT, net + VAT − withholding = total.
Three outcomes: Valid, NeedsReview (with all the reasons), Rejected (not a usable invoice).

**What I built:**
- src/InvoiceDesk.Core – Invoice and InvoiceLine records, CheckResult (Valid | NeedsReview | Rejected)
  as a C# 15 closed hierarchy, InvoiceRules.Check, TurkishTax (KDV rates, VKN check digit). No AI here.
- tests/InvoiceDesk.Core.Tests – an EU and a Turkish invoice; each test breaks one thing with "with".
- Directory.Build.props – CS8509 (a switch missing a case) is an error in every project.
- src/InvoiceDesk.Samples – the golden set: 20 invoices from C# data (fixed seed), each as a PDF
  (QuestPDF) and an expected.json, with the expected verdict from my own rules.
- labs/Step2.ParseByHand – PdfPig reads the PDF text, llama3.2 is asked for JSON in the prompt,
  I parse it with strict System.Text.Json, and compare with the golden set.

**Numbers:**
- 14 tests (8 facts + 6 VKN rows), 0 failed, under 1 s, the same result every run (no model involved).
- Golden set: 20 invoices, 12 EU + 8 Turkish; 15 Valid, 5 NeedsReview
  (total-wrong, line-wrong, due-before-issue, old-kdv-18, vkn-typo).
- JSON in the prompt, llama3.2: parsed 0/20. Every answer WAS valid JSON (no prose, no markdown),
  but "Number" came back as a number (2041, not "INV-2041").
- llama3.2 speed: first call 17.6 s (cold), then 3.3–6.3 s per invoice; Turkish ones slower
  (more tokens). One run of 20 ≈ 80 s.

**What I learned:**
- Keep the rules out of the AI: fast, deterministic, testable like any domain code.
- Collect all the reasons, not just the first: the reviewer sees everything that's wrong at once.
- "with" on a record = copy and change one property: one known-good invoice, one broken thing per test.
- To test one rule, keep everything else consistent (the 18 % test changes rate, VAT, withholding and
  total together, so only the rate is wrong).
- [Theory] + [InlineData]: one test method, many input rows. Right for "many inputs, one rule".
- C# 15 "closed": every subtype is in this assembly, so a switch can be checked for every case.
  No "_ => throw" needed, and a new outcome breaks the build everywhere it isn't handled.
- C# 15 "union" is for combining types that aren't related (step 2D: Invoice or a failure).
- Turkey: KDV 20 / 10 / 1 % (0 for exemptions) since July 2023; 18 % is the old rate.
  Tevkifat: the buyer keeps part of the KDV (e.g. 5/10) and pays it to the tax office;
  amount payable = net + KDV − withheld KDV.
- VKN: 10 digits, the last is a check digit from the first nine. C# catches a misread VKN with no AI.
- A real e-Fatura is UBL-TR XML: parse it, no AI needed. AI is for PDFs, scans, e-Arşiv printouts,
  foreign suppliers: where there's nothing structured to parse.
- Golden data from ONE source: the same C# object becomes the PDF and the expected.json, so the truth
  is exact by construction. A fixed seed makes the set the same on every run.
- The generator checks itself: printing each verdict showed every planned mistake, and nothing else.
- ToString("N2", culture): en-GB writes 1,240.00, tr-TR writes 1.240,00 – the same decimal.
- A field's NAME is part of the prompt: "Number" made the model return a number. Plain-text prompts
  can't say "this is a string"; a JSON schema can.
- Valid JSON ≠ the right shape ≠ the right values. llama3.2 took a price as the invoice number (05-NL)
  and invented the Turkish invoice numbers (13, 456, 16650000…).
- llama3.2 damages Turkish text ("A.Ş." → "Aü", "Şti." → "Çti", even an invented "Özgürtasiye"):
  the same weakness as nomic-embed-text in step 0.
- Fixing a model's output by hand is an arms race. Fix the shape with a schema; judge the values
  with rules and evals.

**Gotchas:**
- Money is decimal, never float/double (floats drift: step 0).
- Math.Round uses banker's rounding by default: 0.025 → 0.02. Invoices need
  MidpointRounding.AwayFromZero: 0.025 → 0.03. Otherwise correct invoices fail the VAT check.
- Compare amounts with a tolerance (one cent), because real invoices round per line.
- "closed" replaces "abstract": a closed type is abstract automatically; writing both is an error.
- Visual Studio has its own copy of the C# compiler. After a new SDK, the editor can show errors the
  real build doesn't have ("closed is preview"). dotnet build in the terminal is the truth.
- My VKN test values prove my code matches the published algorithm, not reality: add one real VKN
  from a real invoice.
- System.Text.Json escapes ş, ğ, ı as \u015F by default: UnsafeRelaxedJsonEscaping keeps them readable
  ("unsafe" only matters when JSON goes into HTML).
- By default System.Text.Json fills a MISSING field with 0 or null, silently.
  RespectRequiredConstructorParameters + RespectNullableAnnotations make it fail loudly.
- QuestPDF needs a license setting (Community: free for individuals and small companies; check terms).
- .NET 11: global.json pins the SDK for this repo; projects target net11.0, so C# 15 is on.

**Answer without notes:**

1. Why typed over parsed?
If I ask for JSON in the prompt and parse it myself, the answer breaks in ways I can't predict. I saw it:
0/20 parsed, because the model decided "Number" was a number. Others add text around the JSON, wrap it
in markdown, write 1.240,00. Typed: MEAI builds a JSON schema from my C# record and sends it with the
request (structured output); the provider keeps the answer to that shape, and MEAI turns it into an
Invoice with decimal and DateOnly. One place can fail (TryGetResult), and after that the compiler checks
everything. But typed means the SHAPE is right, not the VALUES (llama3.2 invented invoice numbers).
That's what the rules and the evals are for.

2. What should happen when the model returns a valid record with a wrong total?
The rules catch it: Net + VAT − withholding ≠ Total → NeedsReview, with the reason. Never fix it
silently: not in C#, not by asking the model again and taking whatever it says. A wrong total has two
possible causes: the model misread the PDF, or the supplier's invoice really is wrong. Re-extracting
with a stronger model (step 4) tells them apart: if both models read the same wrong total, it's the
invoice. Either way a person decides, and the evals count how often it happens.