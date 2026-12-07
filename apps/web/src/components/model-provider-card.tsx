"use client";

import { useState } from "react";
import { ArrowUp, PlugZap, Plus, RotateCcw, Save, X } from "lucide-react";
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
import { Textarea } from "@/components/ui/textarea";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { ApiError, api, fieldError } from "@/lib/api";
import { PRESETS, type PriceErrors, checkPrices, endpointToSend, parsePrice, presetById, presetOf, priceText } from "@/lib/model-presets";
import type { ModelProfile, ModelSettings } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const statusText = { Connected: "Connected", Failed: "Test failed", NotTested: "Saved, not tested" } as const;
const statusTone = { Connected: tone.success, Failed: tone.destructive, NotTested: tone.muted } as const;

interface KeyFieldProps {
  id: string;
  preset: { keyRequired: boolean; keyIsJson: boolean };
  value: string;
  onChange: (v: string) => void;
  error: string | undefined;
  storedHint: string | null;
}

/** The API key, or for Vertex AI the service account key file (JSON). Never shown again once stored. */
export function KeyField({ id, preset, value, onChange, error, storedHint }: KeyFieldProps) {
  const name = preset.keyIsJson ? "Service account key (JSON)" : "API key";
  return (
    <div className="space-y-2 sm:col-span-2">
      <Label htmlFor={id}>
        {name}{preset.keyRequired ? "" : " (optional)"}
        {storedHint ? ` (stored: ${storedHint}; leave empty to keep it)` : ""}
      </Label>
      {preset.keyIsJson
        ? <Textarea id={id} rows={4} spellCheck={false} autoComplete="off" className="font-mono text-xs" value={value}
                    placeholder='{"type": "service_account", ...}' onChange={(e) => onChange(e.target.value)} aria-invalid={!!error} />
        : <Input id={id} type="password" autoComplete="off" value={value} onChange={(e) => onChange(e.target.value)} aria-invalid={!!error} />}
      {error && <p className="text-sm text-destructive">{error}</p>}
    </div>
  );
}

interface PriceFieldsProps {
  idPrefix: string;
  input: string;
  output: string;
  onInput: (v: string) => void;
  onOutput: (v: string) => void;
  inputError: string | undefined;
  outputError: string | undefined;
}

/** Prices per million tokens. Left empty, calls are counted but their cost is shown as unknown. */
export function PriceFields({ idPrefix, input, output, onInput, onOutput, inputError, outputError }: PriceFieldsProps) {
  return (
    <>
      <div className="space-y-2">
        <Label htmlFor={`${idPrefix}-input-price`}>Input price per million tokens (USD, optional)</Label>
        <Input id={`${idPrefix}-input-price`} inputMode="decimal" value={input} onChange={(e) => onInput(e.target.value)} aria-invalid={!!inputError} />
        {inputError && <p className="text-sm text-destructive">{inputError}</p>}
      </div>
      <div className="space-y-2">
        <Label htmlFor={`${idPrefix}-output-price`}>Output price per million tokens (USD, optional)</Label>
        <Input id={`${idPrefix}-output-price`} inputMode="decimal" value={output} onChange={(e) => onOutput(e.target.value)} aria-invalid={!!outputError} />
        {outputError && <p className="text-sm text-destructive">{outputError}</p>}
      </div>
    </>
  );
}

const MAX_FALLBACKS = 5;

interface FallbackListProps {
  profiles: ModelProfile[];
  value: string[];
  onChange: (ids: string[]) => void;
  error: string | undefined;
}

/** The models tried, in order, when the first one cannot answer. Chosen from the model profiles below. */
function FallbackList({ profiles, value, onChange, error }: FallbackListProps) {
  const byId = new Map(profiles.map((p) => [p.id, p]));
  const remaining = profiles.filter((p) => !value.includes(p.id));
  const move = (i: number) => onChange(value.map((id, j) => (j === i - 1 ? value[i] : j === i ? value[i - 1] : id)));
  return (
    <div className="space-y-2 sm:col-span-2">
      <Label id="model-fallbacks-label">Fallback models</Label>
      <p className="text-xs text-muted-foreground">
        Tried in this order when the model above (or a project&apos;s own model) cannot answer. Add models under Model profiles.
      </p>
      {value.length > 0 && (
        <ol aria-labelledby="model-fallbacks-label" className="divide-y rounded-lg border">
          {value.map((id, i) => (
            <li key={id} className="flex items-center gap-2 px-3 py-1.5">
              <span className="w-5 text-muted-foreground">{i + 1}.</span>
              <span className="flex-1">{byId.get(id)?.name ?? "A deleted model"}</span>
              {i > 0 && (
                <Button type="button" variant="ghost" size="icon-sm" aria-label={`Move ${byId.get(id)?.name ?? "model"} up`} onClick={() => move(i)}>
                  <ArrowUp aria-hidden strokeWidth={1.75} />
                </Button>
              )}
              <Button type="button" variant="ghost" size="icon-sm" aria-label={`Remove ${byId.get(id)?.name ?? "model"}`}
                      onClick={() => onChange(value.filter((x) => x !== id))}>
                <X aria-hidden strokeWidth={1.75} />
              </Button>
            </li>
          ))}
        </ol>
      )}
      {remaining.length > 0 && value.length < MAX_FALLBACKS && (
        <Select items={remaining.map((p) => ({ value: p.id, label: p.name }))} value={null}
                onValueChange={(v) => { if (v) onChange([...value, v]); }}>
          <SelectTrigger aria-label="Add a fallback model" className="w-72 max-w-full">
            <Plus aria-hidden strokeWidth={1.75} /><SelectValue placeholder="Add a fallback model" />
          </SelectTrigger>
          <SelectContent>{remaining.map((p) => <SelectItem key={p.id} value={p.id}>{p.name}</SelectItem>)}</SelectContent>
        </Select>
      )}
      {profiles.length === 0 && <p className="text-xs text-muted-foreground">No model profiles yet.</p>}
      {error && <p className="text-sm text-destructive">{error}</p>}
    </div>
  );
}

interface FormProps {
  settings: ModelSettings;
  profiles: ModelProfile[];
  onChanged: () => void;
}

function Form({ settings, profiles, onChanged }: FormProps) {
  const [mode, setMode] = useState(settings.mode);
  const [presetId, setPresetId] = useState(presetOf(settings.provider, settings.endpoint).id);
  const preset = presetById(presetId);
  const [inputPrice, setInputPrice] = useState(priceText(settings.inputPricePerMillion));
  const [outputPrice, setOutputPrice] = useState(priceText(settings.outputPricePerMillion));
  const [fallbacks, setFallbacks] = useState<string[]>(settings.fallbackProfileIds ?? []);
  const [model, setModel] = useState(settings.model ?? "");
  const [endpoint, setEndpoint] = useState(settings.endpoint ?? preset.endpoint ?? "");
  const [apiVersion, setApiVersion] = useState(settings.apiVersion ?? "2024-10-21");
  const [apiKey, setApiKey] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [priceErrors, setPriceErrors] = useState<PriceErrors>({});
  const [busy, setBusy] = useState<"save" | "test" | "reset" | null>(null);
  const stored = settings.source === "database";

  function choose(id: string) {
    const next = presetById(id);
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
    const checked = mode === "live" ? checkPrices(inputPrice, outputPrice) : {};
    setPriceErrors(checked);
    if (Object.keys(checked).length > 0) return;
    const body = {
      mode, provider: preset.provider, model,
      endpoint: endpointToSend(preset, endpoint),
      apiVersion: preset.provider === "azure-openai" ? apiVersion : "",
      apiKey: apiKey || null,
      fallbackProfileIds: fallbacks,
      inputPricePerMillion: parsePrice(inputPrice),
      outputPricePerMillion: parsePrice(outputPrice),
      clearPrices: inputPrice.trim() === "" && outputPrice.trim() === "",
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
              <Label htmlFor="model-endpoint">{preset.endpointLabel}</Label>
              <Input id="model-endpoint" value={endpoint} onChange={(e) => setEndpoint(e.target.value)}
                     placeholder={preset.endpointPlaceholder} aria-invalid={!!field("endpoint")} />
              {field("endpoint") && <p className="text-sm text-destructive">{field("endpoint")}</p>}
            </div>
          )}
          <KeyField id="model-key" preset={preset} value={apiKey} onChange={setApiKey} error={field("apiKey")}
                    storedHint={settings.keyConfigured && stored && preset.provider === settings.provider ? settings.keyHint : null} />
          <PriceFields idPrefix="model" input={inputPrice} output={outputPrice} onInput={setInputPrice} onOutput={setOutputPrice}
                       inputError={priceErrors.inputPricePerMillion ?? field("inputPricePerMillion")}
                       outputError={priceErrors.outputPricePerMillion ?? field("outputPricePerMillion")} />
          <FallbackList profiles={profiles} value={fallbacks} onChange={setFallbacks} error={field("fallbackProfileIds")} />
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
interface CardProps {
  /** Changes when the model profiles change, so the fallback list shows their current names. */
  refreshKey?: number;
  /** Called after a save, so the profiles card shows which profiles are fallbacks now. */
  onSaved?: () => void;
}

export function ModelProviderCard({ refreshKey = 0, onSaved }: CardProps) {
  const [version, setVersion] = useState(0);
  const settings = useApi<ModelSettings>("/admin/model", version);
  const profiles = useApi<ModelProfile[]>("/admin/model/profiles", refreshKey);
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
        {s && <Form key={`${s.source}-${s.updatedAt ?? ""}`} settings={s} profiles={profiles.data ?? []} onChanged={() => { setVersion((v) => v + 1); onSaved?.(); }} />}
      </CardContent>
    </Card>
  );
}
