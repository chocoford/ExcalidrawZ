namespace ExcalidrawZ.Canvas.Hosting;

internal static class CanvasBridgeBootstrap
{
    public const string Script = """
        (() => {
          const protocolVersion = 1;
          const sceneKeys = new Set(["elements", "appState", "files"]);
          let coreReady = false;
          let hasDocument = false;
          let isApplyingDocument = false;
          let documentMetadata = {};

          const post = (event, payload = {}, correlationId) => {
            const message = {
              protocolVersion,
              messageId: crypto.randomUUID(),
              event,
              payload,
            };
            if (correlationId) {
              message.correlationId = correlationId;
            }
            window.chrome?.webview?.postMessage(message);
          };

          const handleCoreMessage = (message) => {
            if (!message || typeof message !== "object") {
              return;
            }

            if (message.event === "onload") {
              coreReady = true;
              post("canvas.ready", {
                runtime: "ExcalidrawZ-core",
                capabilities: [
                  "document.open",
                  "document.requestSnapshot",
                  "canvas.setTheme",
                  "images",
                ],
              });
              return;
            }

            if (message.event === "onStateChanged" && hasDocument && !isApplyingDocument) {
              const state = message.data?.data;
              if (state?.dirty || state?.contentDirty || state?.appStateDirty) {
                post("document.changed", { isDirty: true });
              }
            }
          };

          const existingWebkit = window.webkit ?? {};
          const existingHandlers = existingWebkit.messageHandlers ?? {};
          window.webkit = {
            ...existingWebkit,
            messageHandlers: {
              ...existingHandlers,
              excalidrawZ: { postMessage: handleCoreMessage },
            },
          };

          const isBridgeMessage = (message) =>
            message &&
            typeof message === "object" &&
            message.protocolVersion === protocolVersion &&
            typeof message.messageId === "string" &&
            typeof message.event === "string" &&
            message.payload &&
            typeof message.payload === "object";

          const retainMetadata = (document) =>
            Object.fromEntries(
              Object.entries(document).filter(([key]) => !sceneKeys.has(key)),
            );

          const receive = async (message) => {
            if (!coreReady || !isBridgeMessage(message)) {
              return;
            }

            const helper = window.excalidrawZHelper;
            if (!helper) {
              post("bridge.error", { message: "ExcalidrawZ-core helper is not ready." }, message.messageId);
              return;
            }

            try {
              switch (message.event) {
                case "document.open": {
                  const document = message.payload.document;
                  if (!document || typeof document !== "object" || Array.isArray(document)) {
                    throw new Error("The document.open payload is invalid.");
                  }

                  isApplyingDocument = true;
                  const bytes = new TextEncoder().encode(JSON.stringify(document));
                  await helper.loadFileBuffer(
                    bytes,
                    message.payload.fileName ?? "windows-document",
                    message.messageId,
                  );
                  documentMetadata = retainMetadata(document);
                  hasDocument = true;
                  post("document.changed", { isDirty: false });
                  queueMicrotask(() => {
                    isApplyingDocument = false;
                  });
                  break;
                }

                case "document.requestSnapshot": {
                  const snapshot = await helper.getCurrentFileSnapshot();
                  const document = {
                    ...documentMetadata,
                    type: documentMetadata.type ?? "excalidraw",
                    version: documentMetadata.version ?? 2,
                    source: documentMetadata.source ?? "https://excalidrawz.com",
                    elements: snapshot.elements ?? [],
                    appState: snapshot.appState ?? {},
                    files: snapshot.files ?? {},
                  };
                  post("document.snapshot", { document }, message.messageId);
                  post("document.changed", { isDirty: false });
                  break;
                }

                case "canvas.setTheme": {
                  const requested = message.payload.theme;
                  const theme = requested === "system"
                    ? window.matchMedia("(prefers-color-scheme: dark)").matches
                      ? "dark"
                      : "light"
                    : requested;
                  if (theme !== "light" && theme !== "dark") {
                    throw new Error("The requested canvas theme is invalid.");
                  }
                  helper.toggleColorTheme(theme);
                  break;
                }
              }
            } catch (error) {
              isApplyingDocument = false;
              post(
                "bridge.error",
                { message: error instanceof Error ? error.message : String(error) },
                message.messageId,
              );
            }
          };

          window.chrome?.webview?.addEventListener("message", (event) => {
            void receive(event.data);
          });
        })();
        """;
}
