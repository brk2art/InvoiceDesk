# InvoiceDesk

An invoice assistant in **.NET 11**, built step by step to learn the .NET AI stack properly.
Everything runs locally with free models through [Ollama](https://ollama.com), and every step is measured.

**The rule behind it: C# decides, the model helps, the person approves.**

![evals](https://github.com/brk2art/InvoiceDesk/actions/workflows/evals.yml/badge.svg)
![How InvoiceDesk works](docs/invoicedesk-flow.png)

## What it does

- **Reads invoices.** The AI reads invoice PDFs (English and Turkish) into a typed C# `Invoice` using structured output.
- **Checks them with plain C#.** The rules check line math, totals, VAT/KDV rates, withholding (tevkifat), Turkish VKN check digits, suppliers and purchase orders. The model never decides whether an invoice is valid.
- **Uses more than one model.** A small model reads first, and a stronger model rereads only when the rules fail (cascade). If a model is down, another takes over (failover).
- **Answers questions.** A review assistant answers questions about invoices by calling read-only C# tools.
- **Checks invoices against contracts (RAG).** It searches supplier contracts with embeddings. The model must quote the clause it used, and C# verifies the quote before comparing it with the invoice.
- **Routes each invoice through a workflow (Microsoft Agent Framework):**
  - extract (AI) → check (C# rules) → human approval
  - Valid invoices are approved automatically, and only doubtful ones wait for a person.
  - The pause is saved as a checkpoint, so a person can approve the next day, after a restart.
- **Is measured in CI.** Every pull request runs 20 test invoices on GitHub Actions with a local model. The gate fails if quality drops, and it never allows a broken invoice to be called Valid.

## Measured results

**Extraction** (20 test invoices with known answers):

| Approach | Correct verdicts |
|---|---|
| Parsing the model's JSON by hand | 0/20 |
| Structured output, llama3.2 | 12/20 |
| Structured output, qwen2.5:7b | 19/20 (about 9× slower) |
| Cascade: llama3.2 first, qwen2.5:7b only when the rules fail | 20/20 |

In every run so far, **no broken invoice was called Valid**. The rules catch the model's mistakes and send the invoice to review.

**Contract search** (10 questions; English and Turkish, including cross-language):

| Setup | Right clause ranked first | In the top 3 |
|---|---|---|
| nomic-embed-text, plain chunks | 5/10 | 8/10 |
| + contract title in every chunk | 7/10 | 9/10 |
| bge-m3 (multilingual) + title + filter by contract | 9/10 | 10/10 |

**Things the measurements taught me:**
- **Noise:** the same model, run twice, gave 10/20 and 9/20. Measure the noise before comparing models.
- **AI judges:** the judge (Microsoft.Extensions.AI.Evaluation) gave 4/5 to an answer that missed a penalty cap, and 1/5 to a correct "this contract doesn't say". Exact facts are checked in C#.

## Project structure

```
src/
  InvoiceDesk.Core       domain model and rules (no AI)
  InvoiceDesk.Ai         extraction, cascade, review assistant
  InvoiceDesk.Samples    generator for the 20 test invoices (PDF + PNG, EN + TR)
tests/
  InvoiceDesk.Core.Tests unit tests for the rules
evals/
  InvoiceDesk.Evals      eval tool: saved reports, compare, CI gate
labs/
  Step0 … Step7          one small lab per learning step
contracts/               four sample supplier contracts
docs/
  learning-notes.md      what I built, measured and learned at each step
```

## Learning steps

- [x] 0. Embeddings and tokens
- [x] 1. Talking to a model: raw HTTP, `IChatClient`, middleware
- [x] 2. Typed extraction: structured output, rules, measuring fields and verdicts
- [x] 3. Tools: the tool loop by hand, then `UseFunctionInvocation`
- [x] 4. Cascade, routing, scanned images, failover
- [x] 5. RAG: chunking, embeddings, filters, grounded answers, VectorData, DataIngestion
- [x] 6. Evaluation: saved reports, noise, AI judge, GitHub Actions gate
- [x] 7. Agent Framework: workflow with human approval ✓, checkpoints ✓, agent with tools and memory
- [x] 8. MCP server
- [x] 9. Blazor UI and Docker Compose

## Run it

You need:
- the .NET 11 SDK
- Ollama, with the models pulled:

```powershell
ollama pull llama3.2
ollama pull qwen2.5:7b
ollama pull bge-m3
```

Then:

```powershell
dotnet run --project src/InvoiceDesk.Samples                        # generate the 20 test invoices
dotnet test                                                          # rules, no AI
dotnet run --project evals/InvoiceDesk.Evals -- --model llama3.2    # eval run, saves a report
dotnet run --project labs/Step7.Workflow                             # workflow with human approval
```

**Or the whole app with Docker** (Ollama runs on your PC):

```powershell
"POSTGRES_PASSWORD=choose-a-password" | Out-File .env -Encoding ascii
dotnet run --project src/InvoiceDesk.Samples
docker compose up --build
```
Open http://localhost:8080 for the invoice list, or http://localhost:8080/review for the review queue.

## Stack

- **Language:** .NET 11, C# 15 (closed hierarchies, union types)
- **Talking to models:** Microsoft.Extensions.AI (`IChatClient`, `IEmbeddingGenerator`, structured output, function invocation, routing and failover), OllamaSharp
- **Search:** Microsoft.Extensions.VectorData (in-memory), Microsoft.Extensions.DataIngestion (preview)
- **Evaluation:** Microsoft.Extensions.AI.Evaluation
- **Agents and workflows:** Microsoft Agent Framework (workflows, human-in-the-loop, checkpoints)
- **Documents:** PdfPig, QuestPDF
- **Testing and CI:** xUnit, GitHub Actions

All invoices, suppliers and contracts are made up for this project.