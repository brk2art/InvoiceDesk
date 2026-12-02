## Step 0 – Tokens and embeddings

**The idea in my words:**
An embedding is an arrow of numbers; similar meaning = similar direction. Cosine measures the direction (1 same, 0 unrelated, -1 opposite) and ignores length.

**What I built:** labs/Step0.Tokens – Cosine by hand, compared with TensorPrimitives.

**Numbers:** mine 0.9925833 = library 0.9925833.

**Gotchas:**
- Floats aren't exact (-1.0000001). Compare with a tolerance, never ==.

**Answer without notes:** (write it when the step is done)