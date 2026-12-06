"use client";

import { useState } from "react";
import { PlugZap, RotateCcw, Save } from "lucide-react";
import { tone } from "@/components/badges";
import { ConfirmButton } from "@/components/confirm-button";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { ApiError, api, fieldError } from "@/lib/api";
import type { ModelProviderKind, ModelSettings } from "@/lib/types";
import { useApi } from "@/lib/use-api";

interface Preset {
  id: string;
  label: string;
  provider: ModelProviderKind;
  /** Fixed endpoint, or null when the user enters one (or the provider's default applies). */
  endpoint: string | null;
  endpointEditable: boolean;
  modelPlaceholder: string;
  keyRequired: boolean;
  help: string;
}

// Gemini, OpenRouter and local servers speak the OpenAI chat-completions protocol, so they are presets of that provider.
const PRESETS: Preset[] = [
  { id: "openai", label: "OpenAI", provider: "openai-compatible", endpoint: null, endpointEditable: false, modelPlaceholder: "gpt-5.1",
    keyRequired: true, help: "An API key from platform.openai.com." },
  { id: "anthropic", label: "Anthropic", provider: "anthropic", endpoint: null, endpointEditable: false, modelPlaceholder: "anthropic-model-name",
    keyRequired: true, help: "An API key from console.anthropic.com. Uses Anthropic's Messages API directly." },
  { id: "azure", label: "Azure OpenAI", provider: "azure-openai", endpoint: null, endpointEditable: true, modelPlaceholder: "my-deployment",
    keyRequired: true, help: "The resource URL, the deployment name as the model, an API version and a key." },
  { id: "gemini", label: "Google Gemini", provider: "openai-compatible", endpoint: "https://generativelanguage.googleapis.com/v1beta/openai",
    endpointEditable: false, modelPlaceholder: "gemini-2.5-flash", keyRequired: true, help: "An API key from Google AI Studio (OpenAI-compatible endpoint)." },
  { id: "openrouter", label: "OpenRouter", provider: "openai-compatible", endpoint: "https://openrouter.ai/api/v1", endpointEditable: false,
    modelPlaceholder: "vendor/model-name", keyRequired: true, help: "An OpenRouter API key; the model name includes its vendor." },
  { id: "ollama", label: "Ollama (local)", provider: "openai-compatible", endpoint: "http://host.docker.internal:11434/v1", endpointEditable: true,
    modelPlaceholder: "llama3.1:8b", keyRequired: false,
    help: "A model served on this machine. host.docker.internal reaches the host from the containers. No key needed." },
  { id: "custom", label: "Other OpenAI-compatible", provider: "openai-compatible", endpoint: null, endpointEditable: true,
    modelPlaceholder: "model-name", keyRequired: false, help: "Any server with an OpenAI-style /chat/completions endpoint, such as vLLM or LM Studio." },
];

function presetOf(s: ModelSettings): Preset {
  if (s.provider === "anthropic") return PRESETS[1];
  if (s.provider === "azure-openai") return PRESETS[2];
  const byEndpoint = PRESETS.find((p) => p.provider === "openai-compatible" && p.endpoint && p.endpoint === s.endpoint && !p.endpointEditable);
  if (byEndpoint) return byEndpoint;
  if (!s.endpoint || s.endpoint === "https://api.openai.com/v1") return PRESETS[0];
  if (s.endpoint.includes(":11434")) return PRESETS[5];
  return PRESETS[6];
}

const statusText = { Connected: "Connected", Failed: "Test failed", NotTested: "Saved, not tested" } as const;
const statusTone = { Connected: tone.success, Failed: tone.destructive, NotTested: tone.muted } as const;

function Form({ settings, onChanged }: { settings: ModelSettings; onChanged: () => void }) {
  const [mode, setMode] = useState(settings.mode);
  const [presetId, setPresetId] = useState(presetOf(settings).id);
  const preset = PRESETS.find((p) => p.id === presetId)!;
  const [model, setModel] = useState(settings.model ?? "");
  const [endpoint, setEndpoint] = useState(settings.endpoint ?? preset.endpoint ?? "");
  const [apiVersion, setApiVersion] = useState(settings.apiVersion ?? "2024-10-21");
  const [apiKey, setApiKey] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState<"save" | "test" | "reset" | null>(null);
  const stored = settings.source === "database";

  function choose(id: string) {
    const next = PRESETS.find((p) => p.id === id)!;
    setPresetId(id);
    setEndpoint(next.endpoint ?? "");
  }

  async function run(kind: "save" | "test" | "reset", action: () => Promise<unknown>) {
    setBusy(kind);
    setError(null);
    try {
      await action();
      setApiKey("");
      onChanged();
    } catch (e) {
      setError(e instanceof ApiError ? e : new ApiError(0, "Something went wrong."));
      onChanged();
    } finally {
      setBusy(null);
    }
  }

  function save(e: React.FormEvent) {
    e.preventDefault();
    const body = {
      mode, provider: preset.provider, model,
      // An empty string clears a stored endpoint, so OpenAI and Anthropic fall back to their default endpoints.
      endpoint: preset.endpointEditable || preset.endpoint ? endpoint : "",
      apiVersion: preset.provider === "azure-openai" ? apiVersion : "",
      apiKey: apiKey || null,
    };
    void run("save", async () => {
      await api("/admin/model", { method: "PUT", body: JSON.stringify(body) });
      // Saving a live model tests it straight away, so a wrong key or model name shows up now.
      if (mode === "live") await api("/admin/model/test", { method: "POST" });
    });
  }

  const field = (k: string) => fieldError(error, k);
  return (
    <form className="space-y-4" onSubmit={save} noValidate>
      <div className="space-y-2">
        <Label id="model-mode-label">Mode</Label>
        <ToggleGroup aria-labelledby="model-mode-label" variant="outline" size="sm" spacing={0} value={[mode]}
                     onValueChange={(v: string[]) => v[0] && setMode(v[0] as "live" | "replay")}>
          <ToggleGroupItem value="live" className="px-3">Live model</ToggleGroupItem>
          <ToggleGroupItem value="replay" className="px-3">Recorded replay</ToggleGroupItem>
        </ToggleGroup>
        <p className="text-xs text-muted-foreground">
          {mode === "live"
            ? "Investigations send the incident (with secrets redacted) to this model for triage."
            : "No model is called. Triage uses recorded runs only and says so when none matches."}
        </p>
      </div>

      {mode === "live" && (
        <div className="grid gap-4 sm:grid-cols-2">
          <div className="space-y-2 sm:col-span-2">
            <Label htmlFor="model-provider">Provider</Label>
            <Select items={PRESETS.map((p) => ({ value: p.id, label: p.label }))} value={presetId} onValueChange={(v) => { if (v) choose(v); }}>
              <SelectTrigger id="model-provider" className="w-72 max-w-full"><SelectValue /></SelectTrigger>
              <SelectContent>{PRESETS.map((p) => <SelectItem key={p.id} value={p.id}>{p.label}</SelectItem>)}</SelectContent>
            </Select>
            <p className="text-xs text-muted-foreground">{preset.help}</p>
          </div>
          <div className="space-y-2">
            <Label htmlFor="model-name">{preset.provider === "azure-openai" ? "Deployment name" : "Model"}</Label>
            <Input id="model-name" value={model} placeholder={preset.modelPlaceholder} onChange={(e) => setModel(e.target.value)} aria-invalid={!!field("model")} />
            {field("model") && <p className="text-sm text-destructive">{field("model")}</p>}
          </div>
          {preset.provider === "azure-openai" && (
            <div className="space-y-2">
              <Label htmlFor="model-api-version">API version</Label>
              <Input id="model-api-version" value={apiVersion} onChange={(e) => setApiVersion(e.target.value)} aria-invalid={!!field("apiVersion")} />
              {field("apiVersion") && <p className="text-sm text-destructive">{field("apiVersion")}</p>}
            </div>
          )}
          {preset.endpointEditable && (
            <div className="space-y-2 sm:col-span-2">
              <Label htmlFor="model-endpoint">{preset.provider === "azure-openai" ? "Resource URL" : "Endpoint"}</Label>
              <Input id="model-endpoint" value={endpoint} onChange={(e) => setEndpoint(e.target.value)}
                     placeholder={preset.provider === "azure-openai" ? "https://my-resource.openai.azure.com" : "http://localhost:8000/v1"}
                     aria-invalid={!!field("endpoint")} />
              {field("endpoint") && <p className="text-sm text-destructive">{field("endpoint")}</p>}
            </div>
          )}
          <div className="space-y-2 sm:col-span-2">
            <Label htmlFor="model-key">
              API key{preset.keyRequired ? "" : " (optional)"}
              {settings.keyConfigured && stored ? ` (stored: ${settings.keyHint}; leave empty to keep it)` : ""}
            </Label>
            <Input id="model-key" type="password" autoComplete="off" value={apiKey} onChange={(e) => setApiKey(e.target.value)} aria-invalid={!!field("apiKey")} />
            {field("apiKey") && <p className="text-sm text-destructive">{field("apiKey")}</p>}
          </div>
        </div>
      )}

      {!settings.credentialStorageAvailable && mode === "live" && (
        <Alert role="alert"><AlertDescription>{settings.credentialStorageProblem} A key cannot be saved until it is set.</AlertDescription></Alert>
      )}
      {error && Object.keys(error.fieldErrors).length === 0 && (
        <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>
      )}
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={busy !== null}>
          <Save aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          {busy === "save" ? (mode === "live" ? "Saving and testing…" : "Saving…") : mode === "live" ? "Save and test" : "Save"}
        </Button>
        {stored && settings.mode === "live" && (
          <Button type="button" variant="outline" disabled={busy !== null} onClick={() => void run("test", () => api("/admin/model/test", { method: "POST" }))}>
            <PlugZap aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            {busy === "test" ? "Testing…" : "Test again"}
          </Button>
        )}
        {stored && (
          <ConfirmButton size="default" confirmVariant="default" disabled={busy !== null}
                         title="Use the environment settings?"
                         description="The model settings saved here, including the stored key, are deleted. The worker goes back to the HAUNTOPS_MODEL_* settings in .env for the next investigation."
                         confirmLabel="Use environment settings"
                         confirmIcon={<RotateCcw aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                         onConfirm={() => void run("reset", () => api("/admin/model", { method: "DELETE" }))}>
            <RotateCcw aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Use environment settings
          </ConfirmButton>
        )}
      </div>
    </form>
  );
}

/** Administrators choose the installation's model provider. Changes apply to the next investigation; no restart. */
export function ModelProviderCard() {
  const [version, setVersion] = useState(0);
  const settings = useApi<ModelSettings>("/admin/model", version);
  const s = settings.data;
  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex flex-wrap items-center gap-2">
          AI model provider
          {s && s.source === "database" && s.mode === "live" && s.status && (
            <Badge variant="outline" className={statusTone[s.status]}>{statusText[s.status]}</Badge>
          )}
          {s && <Badge variant="outline">{s.source === "database" ? "Set here" : "From .env"}</Badge>}
        </CardTitle>
        <CardDescription>
          The key is encrypted before it is stored and never shown again. Settings saved here replace the HAUNTOPS_MODEL_* settings in .env.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-4 text-sm">
        {settings.loading && !s && <LoadingBlock rows={2} />}
        {settings.error && <ErrorBlock message={settings.error} onRetry={settings.reload} />}
        {s && s.source === "database" && s.lastCheckResult && (
          <p className={s.status === "Failed" ? "text-destructive" : "text-muted-foreground"} role="status">
            Last test{s.lastCheckedAt ? ` (${new Date(s.lastCheckedAt).toLocaleString()})` : ""}: {s.lastCheckResult}
          </p>
        )}
        {s && s.source === "environment" && (
          <p className="text-muted-foreground">
            Now from .env: {s.environment.mode === "live" ? `live, ${s.environment.provider}${s.environment.model ? `, model ${s.environment.model}` : ""}` : "recorded replay"}.
          </p>
        )}
        {s && <Form key={`${s.source}-${s.updatedAt ?? ""}`} settings={s} onChanged={() => setVersion((v) => v + 1)} />}
      </CardContent>
    </Card>
  );
}
