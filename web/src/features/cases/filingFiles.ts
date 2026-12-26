// The files of a filing packet (roadmap 1.8, D26), in words shared by the filings list and the forms that send one.

export const filesText = (count: number) => (count === 1 ? '1 file' : `${count} files`);

/** Who makes the copy the prosecutor is given, where this user's own leaves files out (D12). */
export const someoneElseDownloads =
  "Somebody who may see protected victims' names must download the packet the prosecutor is given.";
