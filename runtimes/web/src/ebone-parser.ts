import type {
  ParsedEanimPackage,
  ParsedEskinPackage,
  EgoSkinPackage,
  EgoAnimationPackage,
  EgoDocument,
  ParsedEbonePackage,
} from "./types.js";

const FLAG_ATLAS_PNG = 1 << 1;
const FLAG_HAS_CHECKSUMS = 1 << 2;

const CRC32_TABLE = (() => {
  const table = new Uint32Array(256);
  for (let i = 0; i < 256; i++) {
    let c = i;
    for (let b = 0; b < 8; b++) {
      c = (c & 1) !== 0 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    }
    table[i] = c >>> 0;
  }
  return table;
})();

export function computeCrc32(bytes: Uint8Array): number {
  let crc = 0xffffffff;
  for (let i = 0; i < bytes.length; i++) {
    crc = CRC32_TABLE[(crc ^ bytes[i]) & 0xff] ^ (crc >>> 8);
  }
  return ~crc >>> 0;
}

/**
 * Parses a Little-Endian .ebone (EGOB) binary container with zero external dependencies.
 */
export function parseEboneBuffer(buffer: ArrayBuffer): ParsedEbonePackage {
  if (buffer.byteLength < 16) {
    throw new Error("Invalid .ebone file: buffer smaller than 16-byte EGOB header.");
  }

  const view = new DataView(buffer);
  const bytes = new Uint8Array(buffer);

  if (bytes[0] !== 0x45 || bytes[1] !== 0x47 || bytes[2] !== 0x4f || bytes[3] !== 0x42) {
    throw new Error("Invalid .ebone magic header; expected 'EGOB'.");
  }

  const version = view.getUint16(4, true);
  if (version !== 1) {
    throw new Error(`Unsupported .ebone container version: ${version}.`);
  }

  const flags = view.getUint16(6, true);
  const jsonLen = view.getUint32(8, true);
  const atlasLen = view.getUint32(12, true);

  const jsonStart = 16;
  const jsonEnd = jsonStart + jsonLen;
  const atlasStart = jsonEnd;
  const atlasEnd = atlasStart + atlasLen;

  if (buffer.byteLength < atlasEnd) {
    throw new Error("Truncated .ebone payload.");
  }

  const jsonBytes = bytes.subarray(jsonStart, jsonEnd);
  const atlasBytes = bytes.slice(atlasStart, atlasEnd);

  let checksumValid = true;
  if ((flags & FLAG_HAS_CHECKSUMS) !== 0) {
    if (buffer.byteLength < atlasEnd + 8) {
      throw new Error("Truncated .ebone CRC32 checksum trailer.");
    }
    const expectedJsonCrc = view.getUint32(atlasEnd, true);
    const expectedAtlasCrc = view.getUint32(atlasEnd + 4, true);
    checksumValid = computeCrc32(jsonBytes) === expectedJsonCrc && computeCrc32(atlasBytes) === expectedAtlasCrc;
  }

  const decoder = new TextDecoder("utf-8");
  const document = JSON.parse(decoder.decode(jsonBytes)) as EgoDocument;
  const atlasMimeType = (flags & FLAG_ATLAS_PNG) !== 0 ? "image/png" : "image/webp";

  return {
    version,
    flags,
    atlasMimeType,
    document,
    atlasBytes,
    checksumValid,
  };
}

export async function loadEboneFromUrl(url: string): Promise<ParsedEbonePackage> {
  const response = await fetch(url);
  if (!response.ok) {
    throw new Error(`Failed to fetch .ebone asset '${url}': HTTP ${response.status}`);
  }
  return parseEboneBuffer(await response.arrayBuffer());
}

function incremental(buffer: ArrayBuffer, magic: "ESKN" | "EANI") {
  const view = new DataView(buffer);
  const bytes = new Uint8Array(buffer);
  const decoder = new TextDecoder("utf-8", { fatal: true });
  if (bytes.length < 20 || decoder.decode(bytes.subarray(0, 4)) !== magic || view.getUint16(4, true) !== 1)
    throw new Error(`Invalid ${magic} header or version`);
  const start = 16 + view.getUint32(8, true);
  const length = view.getUint32(12, true);
  const end = start + length;
  if (end + 4 !== bytes.length || (magic === "EANI" && length !== 0))
    throw new Error(`Invalid ${magic} payload length`);
  if (computeCrc32(bytes.subarray(0, end)) !== view.getUint32(end, true))
    throw new Error(`${magic} CRC32 mismatch`);
  const payload = JSON.parse(decoder.decode(bytes.subarray(16, start)));
  return {
    payload,
    atlasBytes: bytes.slice(start, end),
    version: 1,
    flags: view.getUint16(6, true),
    checksumValid: true,
  };
}

export function parseEskinPackage(buffer: ArrayBuffer): ParsedEskinPackage {
  const { payload, ...header } = incremental(buffer, "ESKN");
  const pkg = payload as EgoSkinPackage;
  if (!pkg?.skin?.id || !pkg.skin.slotAttachments || !Array.isArray(pkg.meshes))
    throw new Error("Invalid ESKN skin");
  return { ...pkg, ...header, atlasMimeType: /png/i.test(pkg.atlasFormat) ? "image/png" : "image/webp" };
}

export function parseEanimPackage(buffer: ArrayBuffer): ParsedEanimPackage {
  const { payload, version, flags, checksumValid } = incremental(buffer, "EANI");
  const pkg = payload as EgoAnimationPackage;
  if (!Array.isArray(pkg?.animations)) throw new Error("Invalid EANI animations");
  return { ...pkg, version, flags, checksumValid };
}
