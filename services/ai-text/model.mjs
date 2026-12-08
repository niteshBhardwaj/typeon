import { createHash } from "node:crypto";
import { createReadStream } from "node:fs";
import { readFile } from "node:fs/promises";
import { join } from "node:path";
import { Tokenizer } from "@huggingface/tokenizers";
import { eld } from "eld/large";
import { InferenceSession, Tensor } from "onnxruntime-node";
import assets from "./model-assets.json" with { type: "json" };

async function verifyAsset(directory, name, expected) {
  const hash = createHash("sha256");
  for await (const chunk of createReadStream(join(directory, name))) hash.update(chunk);
  if (hash.digest("hex") !== expected) throw new Error("Unexpected SHA-256 for the Word detector asset " + name);
}

export async function openAiTextModel(directory) {
  await Promise.all(Object.entries(assets.sha256).map(([name, hash]) => verifyAsset(directory, name, hash)));
  const readJson = async name => JSON.parse(await readFile(join(directory, name), "utf8"));
  const tokenizer = new Tokenizer(await readJson("tokenizer.json"), await readJson("tokenizer_config.json"));
  const session = await InferenceSession.create(join(directory, "model.onnx"), {
    executionProviders: ["cpu"], intraOpNumThreads: 2, interOpNumThreads: 1,
  });

  return {
    isEnglish(text) {
      const result = eld.detect(text);
      return result.language === "en" && result.isReliable();
    },
    async score(text) {
      const { ids, attention_mask } = tokenizer.encode(text, { add_special_tokens: true });
      if (ids.length > 512 || ids.length < 3) return null;
      const tensor = values => new Tensor("int64", BigInt64Array.from(values, value => BigInt(value)), [1, ids.length]);
      const output = await session.run({ input_ids: tensor(ids), attention_mask: tensor(attention_mask) });
      const logits = output[session.outputNames[0]].data;
      if (logits.length !== 2 || !logits.every(Number.isFinite)) throw new Error("Invalid detector logits.");
      return 1 / (1 + Math.exp(logits[0] - logits[1]));
    },
    close: () => session.release(),
  };
}
