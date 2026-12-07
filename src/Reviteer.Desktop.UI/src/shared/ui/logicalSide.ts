import { Direction as DirectionPrimitive } from "radix-ui"

export type TextDirection = "ltr" | "rtl"
export type LogicalSide = "top" | "bottom" | "start" | "end" | "left" | "right"
export type PhysicalSide = "top" | "bottom" | "left" | "right"

/** Maps `start`/`end` to the physical edge for the given direction; physical sides pass through. */
export function resolvePhysicalSide(side: LogicalSide, dir: TextDirection): PhysicalSide {
  if (side === "start") return dir === "rtl" ? "right" : "left"
  if (side === "end") return dir === "rtl" ? "left" : "right"
  return side
}

/** Radix DirectionProvider wins, then the document `dir` attribute set by the locale. */
export function useOverlayDirection(): TextDirection {
  const contextDir = DirectionPrimitive.useDirection()
  if (contextDir === "rtl") return "rtl"
  return typeof document !== "undefined" && document.documentElement.dir === "rtl" ? "rtl" : "ltr"
}
