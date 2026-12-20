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
