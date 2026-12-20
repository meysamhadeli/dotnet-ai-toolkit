---
type: 'llm'
weight: 2
---

PASS if the answer uses `VectorStore` and `VectorStoreCollection<TKey, TRecord>` with `[VectorStoreKey]`, `[VectorStoreData]`, and `[VectorStoreVector]`, gets embeddings from `IEmbeddingGenerator`, and queries with `SearchAsync`. It should separate ingestion (chunk documents, embed, upsert) from querying (embed the question, search with a top limit and filter, pass the chunks to `IChatClient` with citations). FAIL if it calls the Qdrant client directly without VectorData, embeds whole documents without chunking, or passes no retrieved context to the model.
