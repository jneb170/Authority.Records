// Saves a file the server produced in the Blazor circuit (1.7 prints and exports). The bytes come over the circuit
// as a stream, never through a URL, so a filter or record number is never in browser history or a proxy log.
export async function saveFile(fileName, contentType, streamRef) {
    const buffer = await streamRef.arrayBuffer();
    const url = URL.createObjectURL(new Blob([buffer], { type: contentType }));
    try {
        const link = document.createElement("a");
        link.href = url;
        link.download = fileName;
        link.rel = "noopener";
        document.body.appendChild(link);
        link.click();
        link.remove();
    } finally {
        // Give the browser a moment to start the download before the object URL goes.
        setTimeout(() => URL.revokeObjectURL(url), 10000);
    }
}
