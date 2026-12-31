---
name: offline-ghjson-model-exploration
description: 2026-12-31 — user is exploring vector embeddings / an offline small model from English↔GHJSON pairs; provider-terms findings and the recommended retrieval-first plan
metadata:
  type: project
---

2026-12-31: the user wants to learn about vector embeddings and is considering generating many
plain-English ↔ GHJSON pairs to ship an "offline" small model users could experiment with.
Exploration only — nothing decided or built.

**Provider terms, as researched (not legal advice; versions in force not confirmed):**
- Anthropic: outputs may train NON-competing models; competing models barred "except as expressly
  approved". Bulk generation on a consumer subscription is the weaker channel; API key is cleaner.
- OpenAI: competing models barred; ChatGPT-plan terms bar "automatically or programmatically"
  extracting Output → scripted bulk generation through Codex on a plan is the weak point. Business
  (API) terms carve out models that "categorize, classify, or organize data" (embeddings/classifiers),
  reportedly only if not distributed/sold commercially.
- DeepSeek: en-US Open Platform terms list "training other models, such as model distillation" as
  a permitted use; user already has a DeepSeek API key in Physalia. Data processed in China — send
  only preset/catalog GHJSON, never users' files.

**Recommended plan (given to the user):** retrieval first (off-the-shelf open embedding model over a
few hundred → few thousand curated definitions; nothing trained) → fine-tune an embedder (1–10k
pairs) → only then a GHJSON-generating model (~10–50k checked pairs for common components). Train on
a STRIPPED representation (names/params/wires, no GUIDs/positions; let Component Resolver + placement
restore them), constrain decoding to the schema, describe FROM real GHJSON rather than invent GHJSON,
augment (paraphrases, sub-graphs, parameter variants: ~2k definitions → 20k+ pairs), and score a
held-out set with Physalia's validators (parses / components resolve / solves).

**How to apply:** if the user returns to this, start from the teaching presets ([[teaching-presets]])
and the component catalog, and offer the retrieval prototype first.
