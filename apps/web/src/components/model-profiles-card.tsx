"use client";

import { useState } from "react";
import { Pencil, PlugZap, Plus, Save, Trash2 } from "lucide-react";
import { tone } from "@/components/badges";
import { ConfirmButton } from "@/components/confirm-button";
import { KeyField, PriceFields } from "@/components/model-provider-card";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { ApiError, api, fieldError } from "@/lib/api";
import { PRESETS, type PriceErrors, checkPrices, endpointToSend, formatCost, parsePrice, presetById, presetOf, priceText } from "@/lib/model-presets";
import type { ModelProfile } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const statusText = { Connected: "Connected", Failed: "Test failed", NotTested: "Not tested" } as const;
const statusTone = { Connected: tone.success, Failed: tone.destructive, NotTested: tone.muted } as const;

interface ProfileFormProps {
  profile: ModelProfile | null;
  onDone: () => void;
  onCancel: () => void;
}

function ProfileForm({ profile, onDone, onCancel }: ProfileFormProps) {
  const [name, setName] = useState(profile?.name ?? "");
  const [presetId, setPresetId] = useState(profile ? presetOf(profile.provider, profile.endpoint).id : "openai");
  const preset = presetById(presetId);
  const [model, setModel] = useState(profile?.model ?? "");
  const [endpoint, setEndpoint] = useState(profile?.endpoint ?? preset.endpoint ?? "");
  const [apiVersion, setApiVersion] = useState(profile?.apiVersion ?? "2024-10-21");
  const [apiKey, setApiKey] = useState("");
  const [inputPrice, setInputPrice] = useState(priceText(profile?.inputPricePerMillion));
  const [outputPrice, setOutputPrice] = useState(priceText(profile?.outputPricePerMillion));
  const [error, setError] = useState<ApiError | null>(null);
  const [priceErrors, setPriceErrors] = useState<PriceErrors>({});
  const [busy, setBusy] = useState(false);
  const field = (k: string) => fieldError(error, k);

  async function save(e: React.FormEvent) {
    e.preventDefault();
    const checked = checkPrices(inputPrice, outputPrice);
    setPriceErrors(checked);
    if (Object.keys(checked).length > 0) return;
    setBusy(true);
    setError(null);
    const body = {
      name, provider: preset.provider, model, endpoint: endpointToSend(preset, endpoint),
      apiVersion: preset.provider === "azure-openai" ? apiVersion : "", apiKey: apiKey || null,
      inputPricePerMillion: parsePrice(inputPrice), outputPricePerMillion: parsePrice(outputPrice),
    };
    try {
      const saved = await api<ModelProfile>(profile ? `/admin/model/profiles/${profile.id}` : "/admin/model/profiles",
        { method: profile ? "PUT" : "POST", body: JSON.stringify(body) });
      // Test straight away, so a wrong key or model name shows up now (as the profile's status in the list). The profile
      // is saved either way, so the form closes: saving it again would create a second one.
      await api(`/admin/model/profiles/${saved.id}/test`, { method: "POST" }).catch(() => undefined);
      onDone();
    } catch (ex) {
      setError(ex instanceof ApiError ? ex : new ApiError(0, "Something went wrong."));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="space-y-4 rounded-lg border p-4" onSubmit={save} noValidate aria-label={profile ? `Edit ${profile.name}` : "New model"}>
      <div className="grid gap-4 sm:grid-cols-2">
        <div className="space-y-2">
          <Label htmlFor="profile-name">Name</Label>
          <Input id="profile-name" value={name} placeholder="Team model" onChange={(e) => setName(e.target.value)} aria-invalid={!!field("name")} />
          {field("name") && <p className="text-sm text-destructive">{field("name")}</p>}
        </div>
        <div className="space-y-2">
          <Label htmlFor="profile-provider">Provider</Label>
          <Select items={PRESETS.map((p) => ({ value: p.id, label: p.label }))} value={presetId}
                  onValueChange={(v) => { if (v) { setPresetId(v); setEndpoint(presetById(v).endpoint ?? ""); } }}>
            <SelectTrigger id="profile-provider" className="w-full"><SelectValue /></SelectTrigger>
            <SelectContent>{PRESETS.map((p) => <SelectItem key={p.id} value={p.id}>{p.label}</SelectItem>)}</SelectContent>
          </Select>
        </div>
        <p className="text-xs text-muted-foreground sm:col-span-2">{preset.help}</p>
        <div className="space-y-2">
          <Label htmlFor="profile-model">{preset.provider === "azure-openai" ? "Deployment name" : "Model"}</Label>
          <Input id="profile-model" value={model} placeholder={preset.modelPlaceholder} onChange={(e) => setModel(e.target.value)} aria-invalid={!!field("model")} />
          {field("model") && <p className="text-sm text-destructive">{field("model")}</p>}
        </div>
        {preset.endpointEditable && (
          <div className="space-y-2">
            <Label htmlFor="profile-endpoint">{preset.endpointLabel}</Label>
            <Input id="profile-endpoint" value={endpoint} placeholder={preset.endpointPlaceholder} onChange={(e) => setEndpoint(e.target.value)}
                   aria-invalid={!!field("endpoint")} />
            {field("endpoint") && <p className="text-sm text-destructive">{field("endpoint")}</p>}
          </div>
        )}
        {preset.provider === "azure-openai" && (
          <div className="space-y-2">
            <Label htmlFor="profile-api-version">API version</Label>
            <Input id="profile-api-version" value={apiVersion} onChange={(e) => setApiVersion(e.target.value)} aria-invalid={!!field("apiVersion")} />
            {field("apiVersion") && <p className="text-sm text-destructive">{field("apiVersion")}</p>}
          </div>
        )}
        <KeyField id="profile-key" preset={preset} value={apiKey} onChange={setApiKey} error={field("apiKey")}
                  storedHint={profile?.keyConfigured && preset.provider === profile.provider ? profile.keyHint : null} />
        <PriceFields idPrefix="profile" input={inputPrice} output={outputPrice} onInput={setInputPrice} onOutput={setOutputPrice}
                     inputError={priceErrors.inputPricePerMillion ?? field("inputPricePerMillion")}
                     outputError={priceErrors.outputPricePerMillion ?? field("outputPricePerMillion")} />
      </div>
      {error && Object.keys(error.fieldErrors).length === 0 && (
        <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>
      )}
      <div className="flex gap-2">
        <Button type="submit" disabled={busy}>
          <Save aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          {busy ? "Saving and testing…" : "Save and test"}
        </Button>
        <Button type="button" variant="outline" disabled={busy} onClick={onCancel}>Cancel</Button>
      </div>
    </form>
  );
}

function prices(p: ModelProfile): string {
  if (p.inputPricePerMillion === null || p.outputPricePerMillion === null) return "no prices (cost unknown)";
  return `${formatCost(p.inputPricePerMillion)} in / ${formatCost(p.outputPricePerMillion)} out per million tokens`;
}

/**
 * Named models administrators add for fallbacks and for projects' own models. Project owners pick among them by name;
 * keys stay here, encrypted.
 */
interface Props {
  onChanged: () => void;
  /** Changes when the installation's fallbacks are saved, so the Fallback badges are current. */
  refreshKey?: number;
}

export function ModelProfilesCard({ onChanged, refreshKey = 0 }: Props) {
  const [version, setVersion] = useState(0);
  const profiles = useApi<ModelProfile[]>("/admin/model/profiles", `${version}:${refreshKey}`);
  const [editing, setEditing] = useState<ModelProfile | "new" | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  const changed = () => { setVersion((v) => v + 1); onChanged(); };

  async function act(id: string, action: () => Promise<unknown>) {
    setBusy(id);
    setError(null);
    try {
      await action();
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Something went wrong.");
    } finally {
      setBusy(null);
      changed();
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>Model profiles</CardTitle>
        <CardDescription>
          Named models for fallbacks and for projects that need their own model. Each has its own key and prices; keys are encrypted and never shown again.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-4 text-sm">
        {profiles.loading && !profiles.data && <LoadingBlock rows={2} />}
        {profiles.error && <ErrorBlock message={profiles.error} onRetry={profiles.reload} />}
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
        {profiles.data && profiles.data.length === 0 && editing === null && (
          <p className="text-muted-foreground">No model profiles yet. Every project uses the model above.</p>
        )}
        {profiles.data && profiles.data.length > 0 && (
          <ul className="divide-y rounded-lg border">
            {profiles.data.map((p) => (
              <li key={p.id} className="space-y-1 px-3 py-2">
                <div className="flex flex-wrap items-center gap-2">
                  <span className="font-medium">{p.name}</span>
                  <Badge variant="outline" className={statusTone[p.status]}>{statusText[p.status]}</Badge>
                  {p.isFallback && <Badge variant="outline">Fallback</Badge>}
                  {p.projectCount > 0 && <Badge variant="outline">{p.projectCount} project{p.projectCount === 1 ? "" : "s"}</Badge>}
                  <span className="ml-auto flex gap-1">
                    <Button variant="ghost" size="sm" disabled={busy !== null} onClick={() => setEditing(p)}>
                      <Pencil aria-hidden data-icon="inline-start" strokeWidth={1.75} />Edit<span className="sr-only"> {p.name}</span>
                    </Button>
                    <Button variant="ghost" size="sm" disabled={busy !== null}
                            onClick={() => void act(p.id, () => api(`/admin/model/profiles/${p.id}/test`, { method: "POST" }))}>
                      <PlugZap aria-hidden data-icon="inline-start" strokeWidth={1.75} />{busy === p.id ? "Testing…" : "Test"}
                      <span className="sr-only"> {p.name}</span>
                    </Button>
                    <ConfirmButton variant="ghost" size="sm" disabled={busy !== null} title={`Delete ${p.name}?`}
                                   description={`Its key is deleted. ${p.projectCount > 0 ? `${p.projectCount} project(s) go back to the installation model. ` : ""}${p.isFallback ? "It is removed from the fallbacks." : ""}`}
                                   confirmLabel="Delete" confirmIcon={<Trash2 aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                                   onConfirm={() => void act(p.id, () => api(`/admin/model/profiles/${p.id}`, { method: "DELETE" }))}>
                      <Trash2 aria-hidden data-icon="inline-start" strokeWidth={1.75} />Delete<span className="sr-only"> {p.name}</span>
                    </ConfirmButton>
                  </span>
                </div>
                <p className="text-muted-foreground">
                  {presetOf(p.provider, p.endpoint).label} · {p.model}{p.endpoint ? ` · ${p.endpoint}` : ""} · {p.keyConfigured ? `key ${p.keyHint}` : "no key"} · {prices(p)}
                </p>
                {p.lastCheckResult && (
                  <p className={p.status === "Failed" ? "text-destructive" : "text-muted-foreground"}>Last test: {p.lastCheckResult}</p>
                )}
              </li>
            ))}
          </ul>
        )}
        {editing !== null ? (
          <ProfileForm key={editing === "new" ? "new" : editing.id} profile={editing === "new" ? null : editing}
                       onDone={() => { setEditing(null); changed(); }} onCancel={() => setEditing(null)} />
        ) : (
          <Button variant="outline" onClick={() => setEditing("new")}>
            <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />Add a model
          </Button>
        )}
      </CardContent>
    </Card>
  );
}
