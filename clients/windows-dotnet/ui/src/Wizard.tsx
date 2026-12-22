import { useEffect, useRef, useState } from "react";
import { host, type FeedItem, type Settings, type Status } from "./host";
import { ArrowLeftIcon, ArrowRightIcon, CheckIcon, DownloadIcon, KeyIcon, MicIcon, PlayIcon, ShieldIcon, SparkIcon } from "./icons";
import { FeedRow } from "./Home";
import { Orb } from "./Orb";
import { useAccount, useKeyState, useSpeech } from "./SettingsPages";

type Brain = "chatgpt" | "key" | "demo";

const keyVendors = [
  { value: "openai:gpt-5.2", label: "OpenAI · GPT-5.2" },
  { value: "anthropic:claude-opus-5-5", label: "Anthropic · Claude Opus 5.5" },
  { value: "gemini:gemini-3-pro", label: "Google · Gemini 3 Pro" },
  { value: "openrouter:qwen/qwen3-vl-235b-a22b-instruct", label: "OpenRouter · Qwen3-VL" },
];

/** First run: the name comes first, then a model, the voice model, and a test in dry run. */
export function Wizard({ settings, status, feed, onDone }: { settings: Settings; status: Status; feed: FeedItem[]; onDone: () => void }) {
  const [step, setStep] = useState(0);
  const [name, setName] = useState(settings.nameChosen ? settings.wakeWord : "");
  const [nameError, setNameError] = useState<string | null>(null);
  const [brain, setBrain] = useState<Brain>(settings.provider.startsWith("chatgpt") ? "chatgpt" : /^(openai|anthropic|gemini|openrouter):/.test(settings.provider) ? "key" : "chatgpt");
  const [keyModel, setKeyModel] = useState(keyVendors.find((v) => settings.provider === v.value)?.value ?? keyVendors[0].value);
  const [apiKey, setApiKey] = useState("");
  const [brainError, setBrainError] = useState<string | null>(null);
  const account = useAccount();
  const keyState = useKeyState(keyModel);
  const speech = useSpeech(settings.speechToText || "parakeet:v3");
  const [testStart, setTestStart] = useState<number | null>(null);
  const [testing, setTesting] = useState(false);
  const nameRef = useRef<HTMLInputElement>(null);
  const steps = 4;

  useEffect(() => {
    if (step === 0) nameRef.current?.focus();
  }, [step]);

  const saveName = async () => {
    const n = name.trim();
    if (!n || !/\p{L}/u.test(n)) {
      setNameError("Give it a name, for example Nova or Jarvis.");
      return;
    }
    await host.call("name.set", { name: n });
    setStep(1);
  };

  const saveBrain = async () => {
    setBrainError(null);
    const provider = brain === "chatgpt" ? "chatgpt-account:" : brain === "key" ? keyModel : "fake:demo";
    if (brain === "chatgpt" && !account.signedIn) {
      setBrainError("Sign in with ChatGPT first, or pick another way.");
      return;
    }
    if (brain === "key" && !apiKey && keyState.startsWith("No ")) {
      setBrainError("Paste your API key first.");
      return;
    }
    try {
      await host.call("settings.save", { settings: { ...settings, provider }, apiKey: apiKey || null });
      setApiKey("");
      setStep(2);
    } catch (e) {
      setBrainError((e as Error).message);
    }
  };

  const runTest = async () => {
    setTesting(true);
    setTestStart(feed.length ? feed[feed.length - 1].id : 0);
    try {
      await host.call("setup.test");
    } finally {
      setTesting(false);
    }
  };

  const finish = async () => {
    await host.call("setup.finish", { name: name.trim() });
    onDone();
  };

  const testFeed = testStart == null ? [] : feed.filter((f) => f.id > testStart && f.kind !== "system");

  return (
    <div className="wizard">
      <div className="wizard-card">
        <div className="steps">
          {Array.from({ length: steps }, (_, i) => (
            <i key={i} className={i < step ? "done" : i === step ? "now" : ""} />
          ))}
        </div>

        {step === 0 && (
          <div className="wizard-step" key="name">
            <Orb state="listening" />
            <h2 style={{ marginTop: 18 }}>What do you want to call your assistant?</h2>
            <p className="sub">This is the name it answers to when you talk to it hands-free. You can change it later in Voice.</p>
            <form
              onSubmit={(e) => {
                e.preventDefault();
                void saveName();
              }}
            >
              <input
                ref={nameRef}
                className="input big"
                style={{ width: "100%" }}
                value={name}
                maxLength={40}
                placeholder="Nova"
                onChange={(e) => {
                  setName(e.target.value);
                  setNameError(null);
                }}
              />
              {nameError && (
                <p className="hint bad" style={{ margin: "8px 0 0" }}>
                  {nameError}
                </p>
              )}
              <div className="name-preview">
                <MicIcon size={16} />
                <span>
                  Say <b>“{name.trim() || "Nova"}, open Notepad”</b>. Names of 5 or more letters are heard more reliably.
                </span>
              </div>
              <div className="wizard-foot">
                <span className="hint">Step 1 of 4</span>
                <button className="btn primary lg" type="submit">
                  Continue <ArrowRightIcon size={16} />
                </button>
              </div>
            </form>
          </div>
        )}

        {step === 1 && (
          <div className="wizard-step" key="brain">
            <h2>How should {name.trim()} think?</h2>
            <p className="sub">Pick the model that sees your screen and decides what to do.</p>
            <div className="stack">
              <button className={`choice${brain === "chatgpt" ? " on" : ""}`} onClick={() => setBrain("chatgpt")}>
                <span className="card-icon">
                  <SparkIcon />
                </span>
                <span>
                  <div className="choice-title">My ChatGPT plan</div>
                  <div className="choice-sub">Sign in with your ChatGPT account. No API key.</div>
                </span>
                <span className="radio" />
              </button>
              <button className={`choice${brain === "key" ? " on" : ""}`} onClick={() => setBrain("key")}>
                <span className="card-icon">
                  <KeyIcon />
                </span>
                <span>
                  <div className="choice-title">An API key</div>
                  <div className="choice-sub">OpenAI, Anthropic, Google or OpenRouter. Kept in Windows Credential Manager.</div>
                </span>
                <span className="radio" />
              </button>
              <button className={`choice${brain === "demo" ? " on" : ""}`} onClick={() => setBrain("demo")}>
                <span className="card-icon">
                  <ShieldIcon />
                </span>
                <span>
                  <div className="choice-title">Just try the offline demo</div>
                  <div className="choice-sub">No account, no network. Pick a real model later in Models.</div>
                </span>
                <span className="radio" />
              </button>
            </div>

            {brain === "chatgpt" && (
              <div className="name-preview" style={{ justifyContent: "space-between" }}>
                <span>
                  {account.error ??
                    (account.signedIn ? (
                      <>
                        <b>Signed in.</b> Nosedive keeps the login safe and renews it.
                      </>
                    ) : (
                      "OpenAI's page also asks for a name; that one only labels Nosedive in your account."
                    ))}
                </span>
                {!account.signedIn && (
                  <button className="btn primary sm" disabled={account.busy} onClick={account.signIn}>
                    {account.busy ? "Finish in your browser…" : "Sign in with ChatGPT"}
                  </button>
                )}
              </div>
            )}
            {brain === "key" && (
              <div className="grid-2" style={{ marginTop: 14 }}>
                <div className="field">
                  <label>Model</label>
                  <select className="select" value={keyModel} onChange={(e) => setKeyModel(e.target.value)}>
                    {keyVendors.map((v) => (
                      <option key={v.value} value={v.value}>
                        {v.label}
                      </option>
                    ))}
                  </select>
                </div>
                <div className="field">
                  <label>API key</label>
                  <input className="input" type="password" value={apiKey} onChange={(e) => setApiKey(e.target.value)} placeholder={keyState.startsWith("A ") ? "Stored. Paste to replace" : "Paste your key"} />
                </div>
              </div>
            )}
            {brainError && (
              <p className="hint bad" style={{ margin: "12px 0 0" }}>
                {brainError}
              </p>
            )}
            <div className="wizard-foot">
              <button className="btn ghost" onClick={() => setStep(0)}>
                <ArrowLeftIcon size={16} /> Back
              </button>
              <button className="btn primary lg" onClick={saveBrain}>
                Continue <ArrowRightIcon size={16} />
              </button>
            </div>
          </div>
        )}

        {step === 2 && (
          <div className="wizard-step" key="voice">
            <h2>Give {name.trim()} ears</h2>
            <p className="sub">Download a speech model so your voice is turned into text on this PC. It never leaves your computer, and it's free.</p>
            <section className="card">
              <div className="row" style={{ borderTop: 0, padding: 0 }}>
                <span className="card-icon">
                  <MicIcon />
                </span>
                <div className="grow">
                  <div className="row-title">Parakeet v3</div>
                  <div className="row-sub" style={{ color: speech.state?.ready ? "var(--teal-3)" : undefined }}>
                    {speech.progress?.text ?? speech.message ?? speech.state?.text ?? "Checking…"}
                  </div>
                  {speech.progress && (
                    <div className={`progress${speech.progress.fraction == null ? " indeterminate" : ""}`} style={{ marginTop: 8 }}>
                      <i style={{ width: speech.progress.fraction != null ? `${speech.progress.fraction * 100}%` : undefined }} />
                    </div>
                  )}
                </div>
                {speech.state?.ready ? (
                  <span className="card-icon">
                    <CheckIcon />
                  </span>
                ) : speech.progress ? (
                  <button className="btn sm" onClick={speech.cancel}>
                    Cancel
                  </button>
                ) : (
                  <button className="btn primary sm" onClick={speech.download}>
                    <DownloadIcon size={15} /> Download
                  </button>
                )}
              </div>
            </section>
            <p className="hint" style={{ marginTop: 12 }}>
              Then hold <span className="kbd">{status.pushToTalk}</span> and speak, or just say “{name.trim()}, …”.
            </p>
            <div className="wizard-foot">
              <button className="btn ghost" onClick={() => setStep(1)} disabled={!!speech.progress}>
                <ArrowLeftIcon size={16} /> Back
              </button>
              <button className="btn primary lg" onClick={() => setStep(3)} disabled={!!speech.progress}>
                {speech.state?.ready ? "Continue" : "Skip for now"} <ArrowRightIcon size={16} />
              </button>
            </div>
          </div>
        )}

        {step === 3 && (
          <div className="wizard-step" key="test">
            <h2>Take it for a spin</h2>
            <p className="sub">
              A quick test in dry run: {name.trim()} looks at your screen and shows what it <i>would</i> do, without touching anything.
            </p>
            {testStart == null ? (
              <button className="btn primary lg" onClick={runTest} disabled={testing}>
                <PlayIcon size={16} /> Run a dry-run test
              </button>
            ) : (
              <div className="test-feed">
                <div className="msg user">Open Notepad and type hello</div>
                {testFeed.filter((f) => f.kind !== "user").map((f) => (
                  <FeedRow key={f.id} item={f} />
                ))}
                {(testing || status.label === "Thinking" || status.label === "Working" || status.connecting) && <div className="msg note">Working…</div>}
              </div>
            )}
            <div className="wizard-foot">
              <button className="btn ghost" onClick={() => setStep(2)}>
                <ArrowLeftIcon size={16} /> Back
              </button>
              <button className="btn primary lg" onClick={finish}>
                <CheckIcon size={16} /> {testStart == null ? "Skip and finish" : "Finish"}
              </button>
            </div>
          </div>
        )}
      </div>
    </div>
  );
}
