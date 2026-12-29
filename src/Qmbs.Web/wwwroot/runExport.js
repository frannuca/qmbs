// Stream the result on demand. Full reports with cash flows can exceed browser data URL limits.
export async function download(name, stream) {
    const blob = new Blob([await stream.arrayBuffer()], { type: "application/json" });
    const link = document.createElement("a");
    link.href = URL.createObjectURL(blob);
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 30000);
}
