## InvoiceDesk – progress

### Setup
- [x] Repo on GitHub, .NET 11 SDK, global.json, net11.0
- [x] Learning notes in docs/learning-notes.md

### Step 0 – Tokens and embeddings
- [x] Cosine similarity by hand, compared with TensorPrimitives
- [x] Embeddings with IEmbeddingGenerator (nomic-embed-text)
- [x] Similarity table, Turkish vs English
- [x] Token counts per language (Microsoft.ML.Tokenizers)

### Step 1 – Talk to a model
- [x] Chat completion by hand (HttpClient, raw JSON)
- [x] Temperature and prompt caching experiment
- [x] IChatClient + streaming
- [x] Own middleware: TimingChatClient, TokenBudgetChatClient (ChatClientBuilder)

### Step 2 – Typed results
- [x] Invoice record, rules, closed CheckResult, tests
- [x] Turkish rules: KDV rates, tevkifat, VKN check digit
- [x] Golden set generator: 20 PDFs + expected.json (QuestPDF)
- [x] JSON by hand: 0/20 parsed
- [x] Structured output: GetResponseAsync<T>, DTO, C# 15 union
- [x] Prompt runs measured, llama3.2 vs qwen2.5:7b (93 % vs 100 %)

### Step 3 – Tools
- [x] A · Master data + matching in C# (code written: run tests, commit)
- [x] B · Tool loop by hand: the model asks, my code runs the lookup
- [x] C · UseFunctionInvocation replaces my loop; read its source
- [x] D · A reviewer's question answered with tools

### Step 4 – Routing
- [x] Fast model first, strong model when the rules flag it
- [x] RoutingChatClient / FailoverChatClient
- [x] Vision model for scanned invoices (DataContent)

### Step 5 – RAG: contract terms
- [x] A: chunk, embed, rank by hand (nomic hit@1 5 → 7 → 8 /10; EN→TR 0/2)
- [x] B: multilingual model + filter (bge-m3 9/10, hit@3 10/10; filter keeps other suppliers out)
- [x] C: contract terms vs invoices (model reads the clause, C# decides)
- [x] D: VectorData + DataIngestion

### Step 6 – Evaluation
- [x] Compare line items too
- [x] Microsoft.Extensions.AI.Evaluation + LLM-as-judge
- [x] Evals in GitHub Actions with a threshold

### Step 7 – Agents
- [x] AIAgent with my tools (Agent Framework)
- [x] Workflow with a human approval step
- [x] Checkpoints: a paused workflow survives a restart (JSON files)

### Step 8 – MCP
- [x] MCP server (ModelContextProtocol package, stdio), the 4 read-only tools
- [x] Own MCP client: console app + local model (qwen2.5:7b) uses the tools
- [x] Use it from Claude Desktop

### Step 9 – UI and running it
- [x] Blazor: invoice list + review queue (Process / Approve / Send back)
- [ ] Edit an invoice's fields before approving
- [ ] Optional: AG-UI + Blazor AI components
- [x] Docker Compose: app + PostgreSQL (Ollama stays on the host for the GPU)
- [x] PostgreSQL: invoice status, checkpoint session per invoice, audit trail
- [ ] Optional: the checkpoints themselves in PostgreSQL (now JSON files in a volume)

### Wrap-up
- [ ] README with my numbers, short demo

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
The model fills a C# record, but C# decides whether to trust it. The rules are plain domain code:
lines = quantity × price, lines add up to net, net × rate = VAT, net + VAT − withholding = total.
Three outcomes: Valid, NeedsReview (with all the reasons), Rejected (not a usable invoice).
The model copies what's printed; C# converts it (dates, signs) and judges it.

**What I built:**
- src/InvoiceDesk.Core – Invoice and InvoiceLine records, CheckResult (Valid | NeedsReview | Rejected)
  as a C# 15 closed hierarchy, InvoiceRules.Check, TurkishTax (KDV rates, VKN check digit). No AI here.
- tests/InvoiceDesk.Core.Tests – an EU and a Turkish invoice; each test breaks one thing with "with".
- Directory.Build.props – CS8509 and CS8655 (a switch missing a case, or null) are errors everywhere.
- src/InvoiceDesk.Samples – the golden set: 20 invoices from C# data (fixed seed), each as a PDF
  (QuestPDF) and an expected.json, with the expected verdict from my own rules.
- labs/Step2.ParseByHand – JSON described in the prompt, parsed by hand with strict System.Text.Json.
- src/InvoiceDesk.Ai – InvoiceExtractor: GetResponseAsync<ExtractedInvoice> (a DTO with dates as printed),
  ToInvoice() converts in C#, and it returns a C# 15 union: Extraction(Invoice, ExtractionFailed).
- labs/Step2.Typed – runs the golden set per model: schema OK, 13 fields compared, verdict, time.

**Numbers:**
- 14 tests, 0 failed, under 1 s, the same result every run (no model involved).
- Golden set: 20 invoices, 12 EU + 8 Turkish; 15 Valid, 5 NeedsReview
  (total-wrong, line-wrong, due-before-issue, old-kdv-18, vkn-typo).
- JSON described in the prompt (llama3.2): parsed 0/20 – "Number" came back as a number.
- Schema (GetResponseAsync<T>): shape OK 20/20 on every run after that.

| Run                                                 | Fields right    | Verdicts right       |
|-----------------------------------------------------|-----------------|----------------------|
| 1. llama3.2, schema only                            | 197/240 (82 %)  | 12/20                |
| 2. + dates copied, C# converts; + label glossary    | 223/240 (93 %)  | 12/20 (a different 12) |
| 3. three prompt changes at once                     | 209/240 (87 %)  | 5/20                 |
| 4. back to run 2, one change (example removed)      | 241/260 (93 %)  | 12/20                |
| qwen2.5:7b, same prompt as run 4                    | 260/260 (100 %) | 19/20                |

- Speed: llama3.2 (2 GB, fits my GPU) median 4.6 s, 20 invoices ≈ 1.8 min.
  qwen2.5:7b (5.1 GB, 55 %/45 % CPU/GPU) median ≈ 40 s, one invoice 105 s, 20 invoices ≈ 17 min.
- Safety: across all runs and both models, none of the 5 broken invoices was ever called Valid.

**What I learned:**

Rules and tests
- Keep the rules out of the AI: fast, deterministic, testable like any domain code.
- Collect all the reasons, not just the first: the reviewer sees everything that's wrong at once.
- "with" on a record: one known-good invoice, one broken thing per test. To test one rule, keep
  everything else consistent (the 18 % test changes rate, VAT, withholding and total together).
- [Theory] + [InlineData]: one test method, many input rows.
- C# 15 "closed": a switch is checked for every case, no "_ => throw"; a new outcome breaks the build.
- C# 15 "union": two unrelated types, one result (Invoice or ExtractionFailed). A union can also be
  empty, so a switch over it needs a null arm.

Turkey
- KDV 20 / 10 / 1 % (0 for exemptions) since July 2023; 18 % is the old rate.
  Tevkifat: the buyer keeps part of the KDV and pays it to the tax office;
  amount payable = net + KDV − withheld KDV.
- VKN: 10 digits, the last is a check digit from the first nine. C# catches a misread VKN with no AI.
- A real e-Fatura is UBL-TR XML: parse it, no AI needed. AI is for PDFs, scans, e-Arşiv printouts,
  foreign suppliers: where there's nothing structured to parse.

Golden data
- ONE source: the same C# object becomes the PDF and the expected.json, so the truth is exact.
  A fixed seed makes the set the same on every run. The generator checks itself with my rules.
- ToString("N2", culture): en-GB writes 1,240.00, tr-TR writes 1.240,00 – the same decimal.

Extraction
- A field's NAME is part of the prompt: "Number" made the model return a number;
  "IssueDateAsPrinted" makes it copy. Use names on purpose.
- Valid JSON ≠ the right shape ≠ the right values. A schema fixes the shape, never the values.
- The model copies, C# converts: dates as printed + DateOnly.TryParseExact took Turkish date errors
  from 8 of 8 to 0. A DTO (ExtractedInvoice) sits between the model and the domain.
- Domain knowledge in the prompt works: the Turkish label glossary fixed VKN-as-number and net/total swaps.
- Example values in a prompt leak into answers ("1.240,00 means 1240.00" → Net 1240.00 on 06-SE).
- Mentioning a field more invites invented values (withholding filled with the VAT amount).
- Change ONE thing per run. Three at once gave 5/20, with no way to tell which change hurt.
- Look per case, not just at the summary: runs 1 and 2 were both 12/20, but not the same 12.
- Measure every field the rules depend on: Country wasn't measured, and it broke the Turkish rules.
- A right verdict can hide a wrong read (15-TR: amounts 1000× too small, still "NeedsReview ✓").
  Measure fields AND verdicts.
- The rules saw more than my measurement (09-SE, 17-TR: line quantities). Compare lines too (step 6).
- The rules are a safety net: a misread almost never adds up, so errors fail toward a person,
  never toward a payment.
- Don't trust a name the model reads (llama3.2 can't write "Ş"). Identify the supplier by VKN and take
  the name and country from my own data (step 3).
- Stop tuning when it plateaus: 20 invoices in one layout, so more tuning = overfitting.
- A bigger model with the same prompt beat all my prompt tuning (100 % vs 93 %), at about 9× the time.
  Fast or accurate is a policy my app decides (step 4).
- My GPU's memory decides which models are fast for me: 2 GB fits, 5.1 GB splits with the CPU.

**Gotchas:**
- Money is decimal, never float/double (floats drift: step 0).
- Math.Round uses banker's rounding by default: 0.025 → 0.02. Invoices need
  MidpointRounding.AwayFromZero: 0.025 → 0.03.
- Compare amounts with a tolerance (one cent), because real invoices round per line.
- "closed" replaces "abstract": a closed type is abstract automatically; writing both is an error.
- Visual Studio has its own copy of the C# compiler. After a new SDK, the editor can show errors the
  real build doesn't have. dotnet build in the terminal is the truth.
- My VKN test values prove my code matches the published algorithm, not reality: add one real VKN.
- System.Text.Json escapes ş, ğ, ı as \u015F by default: UnsafeRelaxedJsonEscaping keeps them readable.
- By default System.Text.Json fills a MISSING field with 0 or null, silently.
  RespectRequiredConstructorParameters + RespectNullableAnnotations make it fail loudly.
- Never accept MM/dd next to dd/MM: 04.11.2026 and 04/11/2026 are different days in Turkey and the US.
- HttpClient's default timeout is 100 s; one invoice took 105 s on qwen2.5:7b.
  new OllamaApiClient(new HttpClient { BaseAddress = …, Timeout = TimeSpan.FromMinutes(5) }, model).
- `ollama ps` shows which model is loaded and where it runs (CPU/GPU split). Ollama unloads a model
  after 5 idle minutes.
- My terminal prints dates as M/d/yyyy: that's the Windows display format, not the data.
- QuestPDF needs a license setting (Community: free for individuals and small companies; check terms).
- .NET 11: global.json pins the SDK for this repo; projects target net11.0, so C# 15 is on.

**Answer without notes:**

1. Why typed over parsed?
JSON described in the prompt: 0/20 parsed, because the model chose its own types ("Number" became a
number). Typed: GetResponseAsync<T> builds a JSON schema from my record and Ollama forces the answer
into that shape: 20/20. One place can fail (TryGetResult), then the compiler checks everything.
But typed means the SHAPE is right, not the VALUES: with a perfect shape, llama3.2 still had only
82 % of fields right. So the model copies (dates as printed), C# converts, and the rules and evals judge.

2. What should happen when the model returns a valid record with a wrong total?
The rules catch it: Net + VAT − withholding ≠ Total → NeedsReview, with the reason. Never fix it
silently: not in C#, not by asking the model again and taking whatever it says. A wrong total has two
causes: the model misread the PDF, or the supplier's invoice really is wrong. A stronger model
re-reading it tells them apart (qwen2.5:7b: 19/20): if it reads the same wrong total, it's the invoice.
My numbers back this: across every run, no broken invoice was called Valid; misreads only sent good
invoices to a person, the safe direction. A person decides, and the evals count how often it happens.

## Step 3 – Tools

**The idea in my words:**
When my C# knows exactly which lookup to make, C# makes it: no model, no tool. Tools are for when the
model has to DECIDE what it needs (a reviewer's question). The model only asks; my code runs the method.

**What I built:**
- src/InvoiceDesk.Core – MasterData (suppliers, purchase orders; bad orders throw) and InvoiceMatching:
  the supplier is found by VKN / VAT number in OUR data, and the official name and country replace what
  the model read. Purchase order checks: exists, same supplier, not fully invoiced, net not above the order.
  An unknown VKN with a wrong check digit gets "probably a typo" in the reason.
- labs/Step3.ToolLoop – the tool loop by hand (dotnet run -- hand): AIFunctionFactory turns C# methods
  into tools; the model answers with FunctionCallContent; my code runs the method and sends a
  FunctionResultContent back. Then the same with UseFunctionInvocation, with a logger inside it.
- src/InvoiceDesk.Ai – ReviewAssistant: four read-only tools (find_invoice, invoices_needing_review,
  find_purchase_order, find_supplier) over invoices already matched in C#. It takes an IChatClient,
  so the caller owns the pipeline (loop limit, logging, model).
- labs/Step3.Review – four reviewer questions, run with both models.

**Numbers:**
- 21 tests, 0 failed.
- My loop and UseFunctionInvocation: the same 3 answers, word for word.
- Inside the middleware: 1st call with 2 messages (system + user), 2nd call with 4 (+ the model's
  request + the tool result). The response holds 3 messages: request, result, answer.
- Review questions (golden set, 7 of 20 invoices need review):

| Question                       | llama3.2                                    | qwen2.5:7b                              |
|--------------------------------|---------------------------------------------|-----------------------------------------|
| 1. Why was INV-2044 flagged?   | ✓ (one lookup)                              | ✓                                       |
| 2. Nordic Paper, which and why | ✓ (list tool with filter), ~2 s             | ✓, ~13 s                                |
| 3. Compare nets (chaining)     | ✗ invoice number used as an order number    | ✓ find_invoice → find_purchase_order    |
| 4. Known supplier?             | ✗ invoice number used as a VAT number       | ✓ mentions the typo (fact from C#)      |

**What I learned:**
- Our own data is the truth, the PDF is a claim. Identify by ID, take the name from our data:
  that fixes "A.Å.÷." where no prompt could.
- The rules now run on the trusted invoice, so the Turkish rules switch on a fact (country from our
  data), not on the model's guess.
- Normalize IDs (spaces, dashes, case), but never guess: a VAT number without its country prefix
  isn't matched. Guessing an ID is how money goes to the wrong supplier.
- The model never sees my code or data: only the tool's name, description and parameter schema.
- The loop: ask → the model returns tool requests → MY code runs them → results go back as
  ChatRole.Tool messages (matched by CallId) → ask again. The model's own turn must go into the history.
- A model can request several tools at once (parallel calls). Dependent calls (step 2 needs step 1's
  result) are where small models fail.
- A tool with an effect called with a made-up argument would be dangerous: tools that change things need
  their arguments checked in C#, or a person's approval. Mine only read.
- A tool's answer is the model's next instruction. null says nothing; { found: false, problem: "…" }
  tells it what went wrong and what to do next.
- The tool's data is trustworthy; the model's prose around it isn't ("Vergütungsnummer").
- Tool names and descriptions are part of the prompt: changing them changed the model's behavior.
- UseFunctionInvocation() is my loop as middleware. A layer added AFTER it sits inside the loop and
  sees every round trip (the step 1 order lesson again).
- What the library adds (FunctionInvokingChatClient): MaximumIterationsPerRequest (default 40),
  MaximumConsecutiveErrorsPerRequest (3), IncludeDetailedErrors (false: a throwing tool sends a generic
  error, so exception details don't leak), AllowConcurrentInvocation (false), TerminateOnUnknownCalls
  (false), no tools on the last round, and ApprovalRequiredAIFunction: the call becomes a
  ToolApprovalRequestContent for a person to approve.
- Models trust tool data completely: both repeated an impossible "-43.30" order. Validate data in C#,
  before a tool returns it (MasterData now throws on a non-positive order).
- Put facts C# can compute INTO the tool result ("probably a typo"): better than hoping the model chains.
- Say where each value comes from. A warning inside a string ("as printed; NOT in our list") was read
  past; separate fields (verifiedSupplier: null, supplierAsPrinted: "…") put it in the data's shape.
- Chaining is a model capability: qwen2.5:7b chained find_invoice → find_purchase_order("PO-77");
  llama3.2 passed the wrong kind of argument and believed "not found".
- "Fake tool calls": after an instruction, llama3.2 knew what to call, but wrote the call as TEXT
  ({"name": "find_invoice", …}) instead of a real tool call; the middleware took it as the final answer.
  Calling tools in the right format is a capability too. Don't parse it out of text: pick a model that
  does tools for tool tasks (step 4: routing).

**Gotchas:**
- The run before saving looked identical: check the output shape ({"found":…}) to know which code ran.
- In a file with top-level statements, classes go at the END, after all the statements.
- My own test data had a bug (an order of "net − 100" on a 56.70 invoice = -43.30). Generated data
  needs the same checks as real data.

**Answer without notes:**

1. Who actually runs the tool?
My code. The model only writes a request: a tool name and arguments (FunctionCallContent). My code decides
whether to run it, runs the C# method, and sends the result back (FunctionResultContent with the same
CallId). The model never touches my database; it only sees what my tool returns. With
UseFunctionInvocation the middleware does this for me, but it's still my code that runs. And if a
model writes a "call" as text instead, nothing runs at all.

2. When should the model call a tool, and when should C# just do the lookup?
If C# knows exactly which lookup to make (after extraction I have the VKN, so look it up), C# does it:
exact, instant, free, no model. A tool is for when the model has to decide what it needs to answer a
question ("why was INV-2048 flagged, and is its order used up?"). Even then, every fact C# can compute
goes into the tool result. Tools that change something need their arguments checked in C#, or a
person's approval (ApprovalRequiredAIFunction), because a model can make arguments up.

## Step 4 – Routing

**The idea in my words:**
Three ways to choose a model: a CASCADE (after the answer: cheap model first, escalate when a check
fails), ROUTING (before the request, by a policy), FAILOVER (when the call itself fails). My rules make
the cascade natural: a misread almost never adds up, so "passed every rule" is a cheap signal to stop.
Routing picks by what I know before the request (does it use tools? does the PDF have a text layer?),
from my own measurements. Failover keeps the app answering when a model is down or too slow.

**What I built:**
- src/InvoiceDesk.Ai – ExtractionCascade: llama3.2 first, matched and checked in C#; qwen2.5:7b only
  when the rules aren't satisfied. One invoice at a time, or batched (all fast first, then strong),
  with IProgress<string> reports. "Both readings fail for the same reasons" = the invoice is wrong.
- InvoiceExtractor.ExtractFromImageAsync: the scan as DataContent (image/png) next to the instructions;
  same schema, same ToInvoice() conversion.
- ExtractedInvoice.ToInvoice() decides what "absent" means (null, "", "-", "N/A" → null).
- InvoiceRules: an invoice number with a space or colon needs review (a label read with the number).
- InvoiceDesk.Samples also renders each invoice as a PNG at 110 dpi (a perfect scan, no text layer).
- labs/Step4.Cascade – the cascade on the golden set: --batch, --only TR; prints the rules' reasons.
- labs/Step4.Router – PolicyRouter (my own IChatClient that forwards to another), the same policy with
  RoutingChatClient.Create (MEAI 10.9+, [Experimental] MEAI001), and an --all-strong baseline.
  The router sits OUTSIDE the tool loop and picks a whole pipeline once per request.
- labs/Step4.Scans – qwen2.5vl:3b reads the PNGs; --text runs the same model on PdfPig's text (control).
- labs/Step4.Failover – FirstThatWorks (my own) and OrderedFailoverChatClient, with a logging layer
  around each client; two outages: primary down (port 11999), primary too slow (3-second timeout).

**Numbers:**

| All 20 golden invoices                       | Verdicts | Fields     | Strong used | Time      |
|----------------------------------------------|----------|------------|-------------|-----------|
| llama3.2 alone (step 2)                      | 12/20    | 93 %       | –           | ≈ 1.8 min |
| qwen2.5:7b alone (step 2)                    | 19/20    | 100 %      | 20/20       | ≈ 17 min  |
| Cascade one by one (before the empty-PO fix) | 14/20    | 259/260    | 16/20       | 24.7 min  |
| Cascade batched                              | 20/20    | 279/280    | 14/20       | 14.0 min  |
| qwen2.5vl:3b reading the PNG (scan)          | 15/20    | 271/280    | –           | median 23.5 s each |
| qwen2.5vl:3b reading PdfPig's text (control) | 16/20    | 276/280    | –           | median 18.2 s each |

- Routing, 4 mixed requests (2 with tools, 2 summaries): my router 78 s, RoutingChatClient 78 s,
  everything on qwen2.5:7b 53 s. Swaps: a summary took 15–17 s on llama3.2 (≈ 4–5 s warm); a tool
  question took 21–27 s after a swap vs 6 s without one.
- qwen2.5vl:3b: 3.5 GB loaded, 57 % CPU / 43 % GPU → my GPU gives Ollama only ≈ 1.5 GB.
- Failover (both modes the same): primary down → HttpRequestException after 4.3 s; primary slow →
  TaskCanceledException after 3.0 s (my timeout); the backup's answer arrived after 9–18 s in total.

**What I learned:**
- Cascade time ≈ fast time + share escalated × (strong time + swap time). It only pays when the fast
  model settles enough cases AND switching models is cheap.
- On a GPU that holds one model at a time, every switch reloads a model. Batching by model (all fast,
  then all strong) = one swap in total: 24.7 → 14.0 min.
- The cascade beat both models alone: the rules pick whichever reading passes, so the models cover for
  each other (17-TR: llama read it right, where qwen alone misread its lines).
- "Passed every rule" is only as good as the rules' coverage: "Invoice No: INV-2046" was accepted
  because no rule checked the number. Fix = one more rule, not a better model.
- Two readings agreeing on the TOTAL doesn't mean the failure is in the total. The real signal is
  two readings failing for the SAME REASONS.
- Before blaming the model, check my own boundary: the model wrote "" for "no purchase order", and my
  matching treated "" as a number. C# decides what "absent" means, once, at the boundary.
- Routing decisions need CURRENT measurements: "llama fails 8/8 Turkish" was measured before two fixes;
  now it passes 2/8.
- A router is just an IChatClient that forwards to another IChatClient: nothing else has to know it
  exists. RoutingChatClient takes the same decision; the library adds the plumbing.
- Where the router sits matters: inside UseFunctionInvocation it would re-decide every round, and the
  last round has no tools, so "tools → strong" would flip to fast. Outside, it decides once.
- Live requests can't be batched: routing between two local models on one small GPU was slower than
  one resident model (78 vs 53 s). Routing pays when the models stay loaded (bigger GPU, separate
  hosts, cloud).
- Route by measured FITNESS, not size: qwen2.5:7b drifted into Chinese mid-summary; llama3.2's
  summaries stayed in English. "No tools → llama3.2" was right for quality, not just speed.
- Free text needs its own checks: a C# guard can catch the wrong language (deterministic); a fluent
  factual error ("VAT 25% of 4.50") needs an evaluation with a judge (step 6).
- Instructions written for one case leak into others: "when found = false, say what the problem is"
  made the model call an empty, correct list "a problem".
- An image is just another content type: DataContent next to TextContent in one ChatMessage.
- Pixels become tokens: an A4 page at 288 dpi ≈ 10,000 image tokens, more than Ollama's 4096 context.
  At 110 dpi ≈ 1,500. Image size is a budget decision.
- Image vs text, same model: almost the same accuracy, DIFFERENT errors. Image: characters (repeated
  digits merged: 1111111114 → 111111111; ı → i; 19 % → 20 %). Text: structure (the first invoice line
  taken as the purchase order; "500 yaprak" taken as the quantity). Plain text loses the layout; the
  image keeps it.
- A model reads what it EXPECTS: 18 % printed, 20 % read (the usual Turkish rate). That erased the
  exact mistake the KDV rule catches; the VAT-amount rule caught it anyway. Overlapping rules cover
  each other's blind spots.
- Master data made the character errors harmless: a misread VAT number isn't in the supplier list
  (→ NeedsReview), and a misspelled name is replaced by ours.
- Route by a fact about the input: no text layer (PdfPig reads nothing) → vision model; text layer →
  the best text model. Idea for later: read text AND image and compare, since their errors differ.
- Failover switches when the CALL fails, not the answer. A cancellation by the caller is not a failure
  (they asked to stop); a timeout is (HttpClient throws while the caller's token is still live).
- Detecting a failure costs time: "connection refused" on localhost took 4.3 s on Windows (::1 and
  127.0.0.1, with retries). Fail fast: 127.0.0.1, or SocketsHttpHandler.ConnectTimeout.
- The timeout is a trade-off: 3 s would send EVERY qwen2.5:7b request to the backup (it needs 20–40 s);
  too long keeps users waiting. Set it from measured latency (P95 + a margin).
- With failover alone, every request pays the detection time while the primary is down. A circuit
  breaker (Microsoft.Extensions.Http.Resilience / Polly) skips a known-dead primary for a while.
- Failover wraps whole pipelines, outside the tool loop: a retry inside it could run a tool twice.
- Log every failed attempt (a silent failover hides an outage), and evaluate the backup model too:
  its answers are different.
- In streaming, failover is only safe before the first piece of text reaches the caller (the library
  tracks OutputCommitted); after that, switching would mix two answers.

**Gotchas:**
- A long batch that prints nothing looks hung: report progress (IProgress<T>).
- Progress<T> posts to the SynchronizationContext, or to the thread pool in a console app: lines can
  come out of order or after the end. In a console, use a synchronous IProgress<T>.
- PurchaseOrder wasn't measured, so the empty string was invisible: measure every field the rules use.
- [Experimental] APIs (MEAI001) are a compile error until I opt in with #pragma warning disable,
  as narrowly as possible.
- The conference slide showed SelectedChatClient; the current source returns IChatClient. Follow
  the code, not the slide.
- CS0104 "ambiguous reference": two imported namespaces have a type with the same name. Check the
  usings at the top first: Visual Studio can add one on its own (System.Reflection.Metadata.Document).
- Ollama version numbers compare part by part: 0.40.2 is newer than 0.7.
- My generated scans are perfect (straight, sharp, white): real scans will do worse. These are the best case.
- OrderedFailoverChatClient is sealed: to be told about each failed attempt, derive from
  FailoverChatClient and override OnRoutingUpdateAsync (it gets a FailoverChatClientAttempt).
- An exception filter (catch … when) leaves the exception untouched when false: original stack trace.
- Read an IEnumerable<ChatMessage> into a list ONCE if I may send it twice: it can be lazy.
- On this machine single-request timings are noisy (heat, CPU/GPU split, swaps): compare whole runs.

**Answer without notes:**

1. Where does the routing policy live, and why in my app rather than in the prompt?
In C#: one Policy.Choose method with its reasons next to it, used by both routers, and the cascade's
decision is my rules' verdict, not a model's opinion. A prompt can't count model swaps, measure cost,
or be tested; C# can, and gives the same decision every time. The models are configuration; the
policy is code.

2. When does a cascade or a router pay off, and when doesn't it?
When the cheap model handles a large share of requests AND switching is cheap. My numbers: the cascade
one by one, with a swap per invoice, was slower than the strong model alone (24.7 vs 17 min); batched,
with one swap, it was faster and more accurate (14.0 min, 20/20). Live routing on my single GPU was
slower than one resident model (78 vs 53 s), but it still chose the better model for summaries, because
qwen2.5:7b drifted into Chinese.

3. How do I read a scanned invoice, and what changes?
PdfPig finds no text layer, so the page goes to a vision model as DataContent (image/png), with the same
instructions, schema and C# conversion. The image size is a token budget (110 dpi ≈ 1,500 tokens).
Accuracy was close to reading text, but the errors are different: characters (repeated digits, ı → i,
18 % read as the expected 20 %) instead of layout. My master data and overlapping rules caught all of them.

4. What does failover protect against, and what does it cost?
A model that is down, erroring or too slow: the next client in the list answers instead. It costs the
time to detect the failure (4.3 s for "refused" on Windows, or the full timeout) on every request while
the primary is down, so it needs a circuit breaker; a timeout set from measured latency, not a guess;
logging of every switch; and evals of the backup model, because its answers differ.

## Step 5 — RAG: searching our own documents

**Idea:** no model knows our contracts. Ingest once: split into chunks → embed → keep the vectors. Ask: embed the question → rank chunks by cosine → give the top few to the model. Measure the **search on its own** first: if retrieval misses, no model can fix the answer.

### Part A — retrieval by hand

**What I built**
- `contracts/`: 4 contracts with 7 numbered clauses each (Delta, Nordic in English; Anka, Başkent in Turkish). Planted: all 4 have similar payment clauses; Başkent requires 45 days ("shorter terms are not accepted").
- `labs/Step5.Retrieval`: one chunk per clause, ID `{contract}#{clause}` (→ citations). All 28 chunks embedded in one `GenerateAsync` call. 10 questions with a known right clause: EN→EN ×5, TR→TR ×3, EN→TR ×2. Prints rank, top 3, hit@1, hit@3.
- Flags: `--title` (contract title in every chunk), `--prefix` (the model's own markers).

**Numbers (nomic-embed-text)**

| Run | hit@1 | hit@3 | EN→EN | TR→TR | EN→TR |
|---|---|---|---|---|---|
| plain | 5/10 | 8/10 | 3/5 | 2/3 | 0/2 |
| --title | 7/10 | 9/10 | 5/5 | 2/3 | 0/2 |
| --title --prefix | 8/10 | 9/10 | 5/5 | 3/3 | 0/2 |

**Learned**
- Plain chunks: the embedding captures *what kind* of clause, not *whose*. "Payment terms with Delta" → Delta's Parties clause first (it has the name); the real payment clause 0.60 vs Nordic's 0.59. Nordic termination → Delta's termination clause won.
- A contextual chunk header (the title) fixed it: right clause 0.60 → 0.83, top 3 all from the right contract. Cutting removes context; put it back.
- Prefixes: small gain (Başkent delivery rank 3 → 1). A question and its answer don't look alike; the marker tells the model which side a text is on.
- Cross-language: EN→TR never first. The name pulled to Başkent's Parties clause; the meaning ("late delivery penalty") pulled to other suppliers' English clauses: right clause at rank 14–28 of 28.
- A miss is silent: the model would get Nordic's penalty (2%/day, max 10%) and state it for Başkent (1%/day, max 5%).
- Scores are not absolute: 0.73 was a wrong top hit, 0.67 a right one. No fixed "relevant above 0.7". Ranks are often decided by 0.01.

### Part B — a multilingual model, and filtering by contract

**What I built**
- Same lab, plus: markers chosen per model (nomic: `search_query:`/`search_document:`; qwen3-embedding: `Instruct: …\nQuery:` on questions only; bge-m3: none), `--filter` (rank only the chunks of the contract we already know), dimensions and ingest time printed.

**Numbers**

| Run | hit@1 | hit@3 | EN→EN | TR→TR | EN→TR |
|---|---|---|---|---|---|
| nomic + title + prefix | 8/10 | 9/10 | 5/5 | 3/3 | 0/2 |
| bge-m3 + title | 9/10 | 10/10 | 5/5 | 3/3 | 1/2 |
| qwen3-embedding:0.6b + title | 8/10 | 10/10 | 4/5 | 3/3 | 1/2 |
| qwen3-embedding + instruction | 8/10 | 9/10 | 4/5 | 3/3 | 1/2 |
| nomic + title + prefix + filter | 8/10 | 9/10 | 5/5 | 3/3 | 0/2 |
| bge-m3 + title + filter | 9/10 | 10/10 | 5/5 | 3/3 | 1/2 |

bge-m3 1024 dims (~1.2 GB), qwen3-embedding:0.6b 1024 dims (639 MB), nomic 768 dims. Ingest 4–6 s warm; 9.9 s with a cold model load.

**Learned**
- Multilingual models fixed the penalty question: rank 14 → 1 ("late delivery penalty" ≈ "Gecikme cezası" at last).
- Remaining miss: Başkent payment at rank 2 — the delivery clause ("3 iş günü içinde") also says "within N days". Only hit@3 is safe → pass 3 clauses.
- Scores live on different scales per model (bge-m3 tops 0.66–0.78, nomic 0.79–0.86). Compare ranks and margins, never raw scores across models. bge-m3 separates better (0.78 vs 0.65 where nomic had 0.77 vs 0.76).
- qwen3's instruction: no visible gain, one question got worse. Its claimed 1–5% is below what 10 questions can show (1 question = 10 points). Small eval sets detect big effects only.
- Filter + nomic: no change — the misses were language misses, not supplier misses. Inside Başkent's 7 clauses the penalty clause was last (7/7). A filter can't give a model a language.
- Filter + bge-m3: same hit@k, but Nordic's penalty clause left the top 3. hit@k doesn't measure what *else* reaches the model; the filter guarantees no other supplier's clause does.
- Decision: bge-m3 + title + filter by contract, top 3 to the model.

**Gotchas**
- `lines.Append("## end")`: a sentinel heading so the last clause is saved.
- `.Select((chunk, j) => …)` lines chunk j up with vector j: filter only *after* that Select.
- Markers belong to one model; another model's markers are noise for a different one.
- A cold model load hides in the first timing.

**Answers**
1. *Why chunk at all?* One text = one vector. A whole contract averages 7 topics into one point: the question finds the document but not the clause. Chunks also keep the prompt small, and a chunk ID is a citation.
2. *Chunk too big / too small?* Too big: the vector blurs topics, more tokens per question, long input gets truncated. Too small: "30 days" without "payment" or the supplier means nothing. Follow the document's structure and add back the context the cut removed (title).
3. *What happens when retrieval misses?* The model answers from what it got — the wrong clause, stated confidently. Generation can't repair retrieval: measure retrieval on its own, cite the chunk ID, let C# check the source.
4. *Why hit@1 and hit@3?* hit@1 matters if you pass one chunk, hit@3 if you pass three; the gap says whether a reranker would help.
5. *What do titles change besides

### Part C — contract terms vs invoices

**What I built:** `labs/Step5.ContractCheck`. C# picks the contract (VAT ID → master data), search picks 3 clauses (bge-m3 + filter), the model returns days + clause ID + exact quote, C# checks the quote against the clause, then compares with the invoice. Unknown → review, never ok.

**Numbers:** 7/7 with qwen2.5:7b, llama3.2 (5× faster) and top 1. Başkent (30 days vs 45) → review, with the Turkish clause quoted.

**Learned**
- First run 3/7: both models wrote `[delta-freight#4]` with brackets. The check failed safely (all review, none ok). The model copies, C# cleans up.
- The 3 ✓ of the first run were luck: right verdict, wrong reason. Always print the why.
- A grounding check proves the quote is real, not that it's the right clause.
- Reading one clause is easy: the small model was enough.

### Part D1 — VectorData (same search, library does it)

**What I built:** `labs/Step5.VectorStore`. `ContractClause` with attributes (`VectorStoreKey`, `VectorStoreData(IsIndexed)`, `VectorStoreVector` on a string → store embeds it). `InMemoryVectorStore` with bge-m3, `UpsertAsync`, `SearchAsync(question, top: 3, Filter)`.

**Numbers:** hit@1 9/10, hit@3 10/10, every score the same as by hand.

**Learned**
- A vector store = my 5B code: store vectors, filter, rank by cosine, take top k.
- `IndexKind`/`IsIndexed` is needed to filter on a field.
- Like `IChatClient` for databases: in-memory today, PostgreSQL later, same search code.

### Part D2 — DataIngestion pipeline (read → chunk → embed → store)

**What I built:** `labs/Step5.Ingestion`. `IngestionPipeline` = `MarkdownReader` + `HeaderChunker` + `VectorStoreWriter` (in-memory, bge-m3). Then the same 10 questions with a filter on `documentid`.

**Numbers:** 28 chunks (same as by hand), hit@1 9/10, hit@3 10/10. Scores ±0.02.

**Learned**
- `HeaderChunker` = my clause chunking, and it adds the title to every chunk (contextual header for free).
- Records are dictionaries (`key`, `content`, `embedding`, `context`, `documentid`), not my class. Keys are GUIDs, so I rebuild the clause ID from `documentid` + `## 4.`.
- Preview library: check what it produces before trusting it.

**Step 5 in one line:** RAG = chunk, embed, search, give the clauses to the model. C# picks the document, search picks the clause, the model reads it, C# checks the quote.

## Step 6 — Evaluation

### Part A — one eval tool, saved reports
**What I built:** `evals/InvoiceDesk.Evals`. Runs the 20 golden invoices through one model, saves a JSON report to `evals/results/`, `--compare` shows fixed/broken cases and the most-wrong fields.

**Numbers (llama3.2, two identical runs):** verdicts 10/20 vs 9/20, fields 255 vs 253/280. One case flipped (17-TR).

**Learned**
- Run the same model twice first: that's the noise. A difference smaller than the noise means nothing.
- With 20 cases, 1 case = 5 points. To see small effects, you need more cases or more runs.
- The per-field count shows where to work: PurchaseOrder fails most (the model copies a table header).
- The flip went the safe way: a misread total → the rules caught it → NeedsReview.

### Part B — an AI judge (Microsoft.Extensions.AI.Evaluation)
**What I built:** `labs/Step6.Judge`. 6 contract questions + 1 planted (searched in the wrong contract). llama3.2 answers from the top 3 clauses; qwen2.5:7b judges with `GroundednessEvaluator` and `EquivalenceEvaluator` (1–5); plus a plain C# key-fact check.

**Numbers:** real answers grounded 5/5, equivalent 3–5. Planted: grounded 1/5, equivalent 1/5.

**Learned**
- The judge is lenient: an answer missing the 5% cap still got 4/5; the C# key check caught it.
- The C# check is brittle: "%1" (Turkish style) failed the "1%" check.
- The planted case: the model correctly said "no information about Başkent" (thanks to the title in each chunk), but the judge scored that correct refusal 1/5.
- A judge score is a model's opinion, not truth. Exact facts → C#. Meaning → judge. Always read a few cases yourself.

### Part C — the eval as a CI gate
**What I built:** `--min-verdicts`, `--min-fields` and a zero-tolerance rule (no broken invoice called Valid) → exit code 1 fails the job. `.github/workflows/evals.yml`: rules tests first, then Ollama + llama3.2 on GitHub's CPU, generate samples, run the gate, upload the report.

**Numbers:** local pass (exit 0) and forced fail (exit 1). GitHub: passed, 10/20, 253/280, ~25 s per invoice on CPU (~8.5 min total), no GPU and no cost.

**Learned**
- The bar sits below the noise (measured ±1 verdict), or the gate fails by chance.
- The hardest rule is the one with zero tolerance: never call a broken invoice Valid.
- Same total, different cases: compare per case, not only totals.
- "A.Å.÷." only on Windows; on Linux the names are clean → an environment problem, not the model.

## Step 7 — Agent Framework

### Part A — a workflow with human approval
**What I built:** `labs/Step7.Workflow`. Extract (AI) → Check (C# rules) → HumanApproval (`RequestPort`, pauses) → Decide. Messages between steps are C# records. Valid/Rejected end at Check; only NeedsReview asks a person.

**Numbers:** 01-DE approved automatically; 04-DE (wrong total) and 15-TR (18% KDV + PO misread) paused for a person.

**Learned**
- "C# decides, the model helps, the person approves" is now a graph, not just a rule.
- Only one step is AI; the workflow is plain C# with typed messages.
- `RequestPort` = the workflow pauses and emits `RequestInfoEvent`; my answer goes back with `SendResponseAsync`.
- The outcome records who decided (rules vs person): that's an audit trail.

### Part B — pause today, approve tomorrow (checkpoints)
**What I built:** `labs/Step7.Checkpoint`. `start` runs until HumanApproval, saves a checkpoint (`FileSystemJsonCheckpointStore`, one session per invoice) and exits. `answer` is a new process: `ResumeStreamingAsync` rebuilds the same workflow, the open `RequestInfoEvent` comes back, I answer, the outcome is yielded.

**Numbers:** 04-DE approved and 15-TR sent back, each across two processes. The second process runs no AI.

**Learned**
- A checkpoint saves where the workflow is, including open questions.
- Both processes must build the same workflow (same structure and executor IDs).
- `blockOnPendingRequest: false` = stop at the question instead of waiting.
- `TryGetDataAs` reads the request's data from the event: the executor doesn't need to print anything.
- Checkpoint files are private data (they contain invoice content): keep them out of git.

### Part C — an agent with tools and memory
**What I built:** `labs/Step7.Agent`. `ChatClientAgent` with the step 3 instructions and 4 read-only tools (exposed from `ReviewAssistant`). The agent adds the tool loop itself. `AgentSession` keeps the conversation; `SerializeSessionAsync` saves it.

**Numbers (qwen2.5:7b):** 3-turn conversation correct; question 2 answered from memory with no tool call. Same follow-up in a new session: the model invented "INV-56", the tool said not found.

**Learned**
- A session = the message list (user, tool calls, tool results, answers), resent on every call. Memory costs tokens, more every turn.
- Without history the model guesses instead of asking. Tools that only return real data stop a guess from becoming a wrong answer.
- Agent = IChatClient + instructions + tools + session. Nothing magic: I built each part by hand in steps 1–3.

## Step 8 — MCP server

### Parts A + B — server and client
**What I built:** `src/InvoiceDesk.Mcp`: stdio MCP server, the same 4 tools (`McpServerTool.Create(AIFunction)` wraps the ReviewAssistant tools). `labs/Step8.McpClient`: starts the server as a child process, `ListToolsAsync`, gives the tools to qwen2.5:7b with `UseFunctionInvocation`. The client references no InvoiceDesk project.

**Numbers:** 4 tools listed with descriptions; both questions answered correctly with one tool call each.

**Learned**
- The MCP server has no model: it offers tools and runs them. The client brings the AI.
- Tools written once: used by the step 3 assistant, the step 7 agent and any MCP client.
- stdout is the MCP channel: logs go to stderr, and the server runs with `--no-build` so build messages don't break the protocol.
- Tool descriptions do the work: the client's prompt is generic.

### Part C — Claude Desktop uses my tools
**What I did:** added `invoicedesk` to `claude_desktop_config.json` (only the `mcpServers` block — the file also holds the app's own settings), fully quit Claude (it keeps running in the tray), restarted.

**Result:** Claude answered "which invoices need review" (7 invoices, correct reasons) and the VKN question using my 4 tools.

**Learned**
- Claude marked its own guess as a guess (INV-2049, "maybe VAT included") — and the guess was wrong; the tool's fact was right.
- The model adds reasoning on top of the tools (VKN differs by one digit → possible spoofing): useful, but it's the model, not C#.
- Tool results (invoice data) go to the cloud model. Fine for made-up data; a company decision for real data.
- Read-only tools can run without asking; tools that change things should always ask.
- Gotchas: don't replace the config file; "Close" isn't "Quit" when the tray icon is on.

## Step 9 — the app

### Part A — Blazor UI
**What I built:** `src/InvoiceDesk.Web` (Blazor, interactive server). `/` lists the 20 invoices with verdicts (no AI, same rules). `/review` runs the step 7 workflow per invoice: Process → approved automatically / rejected / waiting; Approve / Send back resumes it. `DemoData` in Samples replaces five copies of the loading code.

**Learned**
- A web app runs from its project folder: paths come from config (`appsettings.json`), not the current folder.
- The workflow outcome is a typed record (`Outcome`), not a sentence: the UI switches on it.
- Restart test: statuses lived in memory → after a restart everything was "Not processed", including decisions. The checkpoints survived on disk, but nothing remembered which belonged to which invoice. State needs a database.

### Part B — PostgreSQL for status and audit trail
**What I built:** PostgreSQL 17 in Docker (localhost only, data in a volume). EF Core (Npgsql) `ReviewDb`: `Reviews` (current status + which checkpoint session belongs to each invoice) and `Events` (append-only audit trail: when, who — system/rules/person —, what). Connection string in user secrets.

**Result:** restart test passed — 04-DE still waiting after a restart, approved afterwards; the audit trail shows every step.

**Learned**
- The checkpoint alone wasn't enough: the app also has to remember which session belongs to which invoice. That mapping is the real state.
- Two kinds of data: current status (updated) and history (only appended, never changed).
- `IDbContextFactory` in a singleton service: a short-lived DbContext per operation.
- Docker installed ≠ Docker running: the engine must be started (Docker Desktop).

### Part C — Docker Compose
**What I built:** a two-stage `Dockerfile` (SDK builds, ASP.NET runtime runs), `.dockerignore`, `docker-compose.yml`: `db` (PostgreSQL 17, healthcheck, not exposed outside) + `web` (config from environment variables, samples mounted read-only, checkpoints in a volume, Ollama on the host via `host.docker.internal`). Password in a gitignored `.env`.

**Result:** `docker compose up --build` → the app on localhost:8080; the audit trail from part B carried over (same volume); Process works from the container (02-NL: llama3.2 misread the VAT → the rules caught it → waits for a person).

**Learned**
- Inside the container there are no user secrets: configuration comes from environment variables (`ConnectionStrings__InvoiceDesk` = `ConnectionStrings:InvoiceDesk`).
- `depends_on` + `service_healthy` = start the app only when the database is ready, not just started.
- Named volumes keep data across `docker compose down` and rebuilds.
- The database is only reachable by the app (no `ports`): less to secure.