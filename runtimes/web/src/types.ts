export interface Vec2 {
  x: number;
  y: number;
}

export interface CanvasSize {
  width: number;
  height: number;
}

export interface Transform2D {
  position: Vec2;
  rotationDegrees: number;
  scale: Vec2;
}

export interface BoneWeight {
  boneIndex: number;
  weight: number;
}

export interface EgoBoneNode {
  id: string;
  name: string;
  parentId?: string | null;
  localTransform: Transform2D;
  length: number;
  role: string;
}

export type StencilMode = "None" | "WriteMask" | "ClipInside" | "ClipOutside";
export type CharacterFramingMode = "FullBody" | "CowboyShot" | "UpperBodyBust";

export interface EgoSlot {
  id: string;
  name: string;
  boneId: string;
  attachmentName?: string | null;
  zOrder: number;
  blendMode: string;
  multiplyColor?: EgoColor;
  screenColor?: EgoColor;
  colorHex: string;
  stencilMaskId?: string | null;
  stencilMode: StencilMode;
  folderGroup: string;
}

export interface EgoMeshVertex {
  position: Vec2;
  uv: Vec2;
  weights: BoneWeight[];
  bottomEdgePinned: boolean;
  parallaxFactor: number;
}

export interface EgoMeshAttachment {
  name: string;
  slotId: string;
  vertices: EgoMeshVertex[];
  triangles: number[];
  hasBottomEdgePinning: boolean;
  parallaxDepth: number;
}

export interface EgoParameter {
  id: string;
  displayName: string;
  group: string;
  minValue: number;
  maxValue: number;
  defaultValue: number;
  currentValue: number;
}

export interface EgoHeadPoseSample {
  gridX: number;
  gridY: number;
  angleXDegrees: number;
  angleYDegrees: number;
  slotOffsets: Record<string, Vec2>;
  slotScales: Record<string, Vec2>;
}

export interface EgoHeadPose25Grid {
  angleXStops: number[];
  angleYStops: number[];
  ellipsoidRadiusX: number;
  ellipsoidRadiusY: number;
  ellipsoidRadiusZ: number;
  samples: EgoHeadPoseSample[];
}

export interface EgoSpringChain {
  id: string;
  name: string;
  boneIds: string[];
  stiffness: number;
  damping: number;
  gravity: number;
  windScale: number;
  inertia: number;
  maxAngleDegrees: number;
  subSteps: number;
}

export interface EgoDocument {
  formatVersion: string;
  name: string;
  canvas: CanvasSize;
  framing: CharacterFramingMode;
  rootOriginImagePx: Vec2;
  atlasFormat: string;
  atlasSize: CanvasSize;
  bones: EgoBoneNode[];
  slots: EgoSlot[];
  meshes: EgoMeshAttachment[];
  parameters: EgoParameter[];
  headPoseGrid?: EgoHeadPose25Grid | null;
  springs: EgoSpringChain[];
  expressions?: EgoExpressionPreset[];
  skins?: EgoSkin[];
  animations?: EgoAnimation[];
  metadata?: Record<string, string>;
}

export interface ParsedEbonePackage {
  version: number;
  flags: number;
  atlasMimeType: string;
  document: EgoDocument;
  atlasBytes: Uint8Array;
  checksumValid: boolean;
}

export type EgoColor = [number, number, number, number];
export type OverlayBadge = "none" | "question" | "exclaim" | "heart" | "sparkle" | "sweat" | "zzz" | "anger";

interface Palette {
  id: string;
  name: string;
  slotMultiplyColors?: Record<string, EgoColor>;
  slotScreenColors?: Record<string, EgoColor>;
}

export interface EgoExpressionPreset extends Palette {
  parameterOverrides: Record<string, number>;
  slotOpacityOverrides?: Record<string, number>;
  overlayBadge?: OverlayBadge | null;
}

export interface EgoSkin extends Palette {
  slotAttachments: Record<string, string>;
}

export interface EgoKeyframe {
  timeSeconds: number;
  valueX: number;
  valueY: number;
  curve: "Linear" | "Stepped" | "Bezier";
  bezierHandles?: number[] | null;
}

export interface EgoTimeline {
  targetId: string;
  targetType: "Parameter" | "Rotate" | "Translate" | "Scale";
  keyframes: EgoKeyframe[];
}

export interface EgoAnimation {
  name: string;
  durationSeconds: number;
  loop: boolean;
  timelines: EgoTimeline[];
}

export interface EgoSkinPackage {
  skin: EgoSkin;
  atlasFormat: string;
  atlasSize: CanvasSize;
  meshes: EgoMeshAttachment[];
}

export interface EgoAnimationPackage {
  sourceFraming: CharacterFramingMode;
  animations: EgoAnimation[];
}

interface IncrementalPackage {
  version: number;
  flags: number;
  checksumValid: boolean;
}

export interface ParsedEskinPackage extends IncrementalPackage, EgoSkinPackage {
  atlasMimeType: string;
  atlasBytes: Uint8Array;
}

export interface ParsedEanimPackage extends IncrementalPackage, EgoAnimationPackage {}

export interface StickerOptions {
  size?: number;
  bustCrop?: boolean;
  whiteOutline?: boolean;
  badge?: string | null;
  backgroundHex?: string | null;
}
