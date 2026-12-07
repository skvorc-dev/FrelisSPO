const snapshotName = "spo-browser-probe.sqlite";

export async function readSnapshot() {
    const directory = await navigator.storage.getDirectory();
    try {
        const handle = await directory.getFileHandle(snapshotName);
        return new Uint8Array(await (await handle.getFile()).arrayBuffer());
    } catch (error) {
        if (error.name === "NotFoundError") {
            return null;
        }
        throw error;
    }
}

export async function writeSnapshot(bytes) {
    const directory = await navigator.storage.getDirectory();
    const handle = await directory.getFileHandle(snapshotName, { create: true });
    const output = await handle.createWritable();
    try {
        await output.write(bytes);
        await output.close();
    } catch (error) {
        await output.abort();
        throw error;
    }
}
