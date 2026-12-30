import type { ModelProviderKind } from "@/lib/types";

export interface Preset {
  id: string;
  label: string;
  provider: ModelProviderKind;
  /** Fixed endpoint, or null when the user enters one (or the provider's default applies). */
  endpoint: string | null;
  endpointEditable: boolean;
  /** What the endpoint field holds, when it is editable. */
  endpointLabel: string;
  endpointPlaceholder: string;
  modelPlaceholder: string;
  keyRequired: boolean;
  /** Vertex AI's key is a service account key file (JSON), entered in a text area. */
  keyIsJson: boolean;
  help: string;
}

const base = { endpointLabel: "Endpoint", endpointPlaceholder: "http://localhost:8000/v1", keyIsJson: false };

// Gemini, OpenRouter and local servers speak the OpenAI chat-completions protocol, so they are presets of that provider.
export const PRESETS: Preset[] = [
  { ...base, id: "openai", label: "OpenAI", provider: "openai-compatible", endpoint: null, endpointEditable: false, modelPlaceholder: "gpt-5.1",
    keyRequired: true, help: "An API key from platform.openai.com." },
  { ...base, id: "anthropic", label: "Anthropic", provider: "anthropic", endpoint: null, endpointEditable: false, modelPlaceholder: "anthropic-model-name",
    keyRequired: true, help: "An API key from console.anthropic.com. Uses Anthropic's Messages API directly." },
  { ...base, id: "azure", label: "Azure OpenAI", provider: "azure-openai", endpoint: null, endpointEditable: true, endpointLabel: "Resource URL",
    endpointPlaceholder: "https://my-resource.openai.azure.com", modelPlaceholder: "my-deployment",
    keyRequired: true, help: "The resource URL, the deployment name as the model, an API version and a key." },
  { ...base, id: "bedrock", label: "Amazon Bedrock", provider: "bedrock", endpoint: null, endpointEditable: true, endpointLabel: "AWS region",
    endpointPlaceholder: "us-east-1", modelPlaceholder: "model id or inference profile id", keyRequired: true,
    help: "A Bedrock API key and the AWS region the model runs in. Calls use Bedrock's Converse API." },
  { ...base, id: "vertex", label: "Google Vertex AI", provider: "vertex", endpoint: null, endpointEditable: true, endpointLabel: "Region",
    endpointPlaceholder: "us-central1", modelPlaceholder: "gemini-2.5-flash", keyRequired: true, keyIsJson: true,
    help: "A service account key (JSON) with the Vertex AI User role, and the region. The key's project is used." },
  { ...base, id: "gemini", label: "Google Gemini", provider: "openai-compatible", endpoint: "https://generativelanguage.googleapis.com/v1beta/openai",
    endpointEditable: false, modelPlaceholder: "gemini-2.5-flash", keyRequired: true, help: "An API key from Google AI Studio (OpenAI-compatible endpoint)." },
  { ...base, id: "openrouter", label: "OpenRouter", provider: "openai-compatible", endpoint: "https://openrouter.ai/api/v1", endpointEditable: false,
    modelPlaceholder: "vendor/model-name", keyRequired: true, help: "An OpenRouter API key; the model name includes its vendor." },
  { ...base, id: "ollama", label: "Ollama (local)", provider: "openai-compatible", endpoint: "http://host.docker.internal:11434/v1", endpointEditable: true,
    modelPlaceholder: "llama3.1:8b", keyRequired: false,
    help: "A model served on this machine. host.docker.internal reaches the host from the containers. No key needed." },
  { ...base, id: "custom", label: "Other OpenAI-compatible", provider: "openai-compatible", endpoint: null, endpointEditable: true,
    modelPlaceholder: "model-name", keyRequired: false, help: "Any server with an OpenAI-style /chat/completions endpoint, such as vLLM or LM Studio." },
];

export const presetById = (id: string): Preset => PRESETS.find((p) => p.id === id) ?? PRESETS[0];

/** The preset a stored provider and endpoint came from. */
export function presetOf(provider: string, endpoint: string | null): Preset {
  const byProvider = PRESETS.find((p) => p.provider === provider && p.provider !== "openai-compatible");
  if (byProvider) return byProvider;
  const byEndpoint = PRESETS.find((p) => p.provider === "openai-compatible" && p.endpoint && p.endpoint === endpoint && !p.endpointEditable);
  if (byEndpoint) return byEndpoint;
  if (!endpoint || endpoint === "https://api.openai.com/v1") return presetById("openai");
  if (endpoint.includes(":11434")) return presetById("ollama");
  return presetById("custom");
}

/** The endpoint to send: an empty string clears a stored one, so providers with a default endpoint use it. */
export const endpointToSend = (preset: Preset, endpoint: string): string => (preset.endpointEditable || preset.endpoint ? endpoint : "");

const DEFAULT_ENDPOINTS: Record<string, string> = { "openai-compatible": "https://api.openai.com/v1", anthropic: "https://api.anthropic.com" };

/** The server a model's key is sent to. Bedrock and Vertex regions are one service. */
function serverOf(provider: string, endpoint: string): string {
  const address = endpoint.trim() || DEFAULT_ENDPOINTS[provider] || "";
  const url = URL.canParse(address) ? new URL(address) : null;
  return `${provider} ${url ? `${url.protocol}//${url.host}` : provider === "bedrock" || provider === "vertex" ? "" : address}`;
}

/** A stored key is only kept for the server it was entered for (the API checks this too). */
export const keepsKey = (stored: { provider: string; endpoint: string | null }, preset: Preset, endpoint: string): boolean =>
  serverOf(stored.provider, stored.endpoint ?? "") === serverOf(preset.provider, endpointToSend(preset, endpoint));

/** "" means not set (the cost stays unknown). */
export function parsePrice(text: string): number | null {
  const t = text.trim();
  return t === "" ? null : Number(t);
}

export interface PriceErrors {
  inputPricePerMillion?: string;
  outputPricePerMillion?: string;
}

/** Checks both prices before sending: numbers only (a comma is not read as a decimal point), and both or neither. */
export function checkPrices(input: string, output: string): PriceErrors {
  const errors: PriceErrors = {};
  const bad = (t: string) => t.trim() !== "" && !/^\d+(\.\d+)?$/.test(t.trim());
  if (bad(input)) errors.inputPricePerMillion = "Enter a number, such as 2.5.";
  if (bad(output)) errors.outputPricePerMillion = "Enter a number, such as 2.5.";
  if (Object.keys(errors).length > 0) return errors;
  if ((input.trim() === "") !== (output.trim() === "")) {
    const message = "Enter both prices, or leave both empty.";
    return input.trim() === "" ? { inputPricePerMillion: message } : { outputPricePerMillion: message };
  }
  return errors;
}

export const priceText = (n: number | null | undefined): string => (n === null || n === undefined ? "" : String(n));

export function formatCost(cost: number | null): string {
  if (cost === null) return "cost unknown";
  return cost < 0.01 && cost > 0 ? `$${cost.toFixed(4)}` : `$${cost.toFixed(2)}`;
}
