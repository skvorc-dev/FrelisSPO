import { spawn } from "node:child_process";
import { once } from "node:events";
import { mkdtemp, readFile, readdir, rm, stat } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { extname, join, resolve, sep } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { gzipSync } from "node:zlib";

const [published, chromePath] = process.argv.slice(2);
if (!published || !chromePath)
    throw new Error("Usage: node verify-browser.mjs <published wwwroot> <Chrome or Chromium>");

const webRoot = resolve(published);
const profile = await mkdtemp(join(tmpdir(), "spo-sqlite-chrome-"));
const contentTypes = new Map([
    [".html", "text/html"], [".css", "text/css"], [".js", "text/javascript"],
    [".json", "application/json"], [".wasm", "application/wasm"],
]);

const server = createServer(async (request, response) => {
    try {
        if (request.method !== "GET") {
            response.writeHead(405).end();
            return;
        }
        const pathname = decodeURIComponent(new URL(request.url, "http://127.0.0.1").pathname);
        const file = resolve(webRoot, "." + (pathname === "/" ? "/index.html" : pathname));
        if (!file.startsWith(webRoot + sep)) {
            response.writeHead(404).end();
            return;
        }
        let bytes;
        if (request.headers["accept-encoding"]?.split(",").some(encoding => encoding.trim() === "br")) {
            bytes = await readFile(file + ".br").catch(() => undefined);
            if (bytes)
                response.setHeader("Content-Encoding", "br");
        }
        bytes ??= await readFile(file);
        response.setHeader("Content-Type", contentTypes.get(extname(file)) ?? "application/octet-stream");
        response.setHeader("Cache-Control", "no-store");
        response.end(bytes);
    } catch {
        response.writeHead(404).end();
    }
});

let chrome;
let socket;
let chromeLog = "";
const exceptions = [];
try {
    server.listen(0, "127.0.0.1");
    await once(server, "listening");
    const origin = "http://127.0.0.1:" + server.address().port;
    chrome = spawn(chromePath, [
        "--headless=new", "--disable-background-networking", "--no-first-run",
        "--no-default-browser-check", "--remote-debugging-address=127.0.0.1",
        "--remote-debugging-port=0", "--user-data-dir=" + profile,
        ...(process.env.SPO_WASM_CHROME_NO_SANDBOX === "1" ? ["--no-sandbox"] : []),
        "about:blank",
    ], { stdio: ["ignore", "ignore", "pipe"] });
    chrome.stderr.on("data", chunk => { chromeLog = (chromeLog + chunk).slice(-6000); });
    let launchError;
    chrome.once("error", failure => { launchError = failure; });

    const debuggerPort = await poll("Chrome debugger", async () => {
        if (launchError || chrome.exitCode !== null || chrome.signalCode !== null)
            throw launchError ?? new Error("Chrome exited before opening its debugger.");
        const portFile = await readFile(join(profile, "DevToolsActivePort"), "utf8").catch(() => "");
        return Number(portFile.split("\n", 1)[0]) || undefined;
    });
    const pages = await (await fetch("http://127.0.0.1:" + debuggerPort + "/json/list")).json();
    const page = pages.find(candidate => candidate.type === "page");
    if (!page)
        throw new Error("Chrome opened without a page target.");

    socket = new WebSocket(page.webSocketDebuggerUrl);
    await once(socket, "open", { signal: AbortSignal.timeout(10000) });
    let id = 0;
    const pending = new Map();
    socket.addEventListener("message", event => {
        const message = JSON.parse(event.data);
        if (message.method === "Runtime.exceptionThrown") {
            const details = message.params.exceptionDetails;
            exceptions.push(details.exception?.description ?? details.text);
        }
        const entry = pending.get(message.id);
        if (!entry)
            return;
        pending.delete(message.id);
        clearTimeout(entry.timer);
        if (message.error)
            entry.reject(new Error(message.error.message));
        else
            entry.resolve(message.result);
    });

    function call(method, params = {}) {
        return new Promise((resolve, reject) => {
            const requestId = ++id;
            const timer = setTimeout(() => {
                pending.delete(requestId);
                reject(new Error("Chrome timed out in " + method));
            }, 10000);
            pending.set(requestId, { resolve, reject, timer });
            socket.send(JSON.stringify({ id: requestId, method, params }));
        });
    }

    async function readResult(previousNavigation) {
        return poll("the browser SQLite checks", async () => {
            let evaluated;
            try {
                evaluated = await call("Runtime.evaluate", {
                    returnByValue: true,
                    expression: "(() => { const node = document.querySelector('#result'); " +
                        "return node && ({ navigation: performance.timeOrigin, state: node.dataset.state, " +
                        "persistence: node.dataset.persistence, checksum: node.dataset.checksum, results: [...node.querySelectorAll('dd')].map(item => item.textContent) }); })()",
                });
            } catch (failure) {
                if (/context|navigation/i.test(failure.message))
                    return undefined;
                throw failure;
            }
            const result = evaluated.result?.value;
            return result && result.navigation !== previousNavigation && result.state !== "running" ? result : undefined;
        });
    }

    await call("Runtime.enable");
    await call("Page.enable");
    await call("Page.navigate", { url: origin });
    const first = await readResult();
    console.log("First load:", first.results.join(" | "));
    const size = await frameworkSize();
    if (size.bytes === 0)
        throw new Error("The published _framework directory contains no files.");
    console.log("Published _framework: " + size.bytes + " bytes (" + size.brotli + " Brotli, " + size.gzip + " gzip fallback files)");

    if (first.state !== "passed" || !/^[0-9A-F]{64}$/.test(first.checksum))
        throw new Error("A browser SQLite check failed or did not return a checksum.");
    if (first.persistence === "saved") {
        await call("Page.reload");
        const reloaded = await readResult(first.navigation);
        console.log("Reload:", reloaded.results.join(" | "));
        if (reloaded.state !== "passed" || reloaded.persistence !== "restored" || reloaded.checksum !== first.checksum)
            throw new Error("The browser did not recover its committed SQLite row after reload.");
    } else if (first.persistence !== "unavailable") {
        throw new Error("Unexpected initial OPFS status: " + first.persistence);
    }
    console.log("PLATFORM-SQLITE " + first.checksum);
    console.log("BROWSER SQLITE OK");
} catch (failure) {
    console.error(failure.message);
    for (const exception of exceptions.slice(-8))
        console.error(exception);
    if (chromeLog)
        console.error(chromeLog);
    process.exitCode = 1;
} finally {
    socket?.close();
    if (chrome?.pid && chrome.exitCode === null && chrome.signalCode === null) {
        chrome.kill();
        await once(chrome, "exit");
    }
    server.closeAllConnections();
    await new Promise(resolve => server.close(resolve));
    await rm(profile, { recursive: true, force: true, maxRetries: 6, retryDelay: 150 });
}

async function poll(description, read) {
    const deadline = Date.now() + 60000;
    while (Date.now() < deadline) {
        const result = await read();
        if (result !== undefined)
            return result;
        await delay(150);
    }
    throw new Error("Timed out waiting for " + description);
}

async function frameworkSize() {
    const directory = join(webRoot, "_framework");
    const files = await readdir(directory, { recursive: true, withFileTypes: true });
    const size = { bytes: 0, brotli: 0, gzip: 0 };
    for (const file of files) {
        if (!file.isFile() || /\.(br|gz)$/.test(file.name))
            continue;
        const path = join(file.parentPath, file.name);
        const compressed = await stat(path + ".br").catch(() => undefined);
        if (compressed) {
            size.bytes += compressed.size;
            size.brotli++;
        } else {
            size.bytes += gzipSync(await readFile(path)).length;
            size.gzip++;
        }
    }
    return size;
}
