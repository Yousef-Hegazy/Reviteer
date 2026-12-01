import * as React from "react"
import { Direction as DirectionPrimitive } from "radix-ui"
import { useTranslation } from "react-i18next"

export function OverlayFocusTracker({
  previousFocusRef,
}: {
  previousFocusRef: React.RefObject<HTMLElement | null>
}) {
  React.useLayoutEffect(() => {
    if (
      typeof document !== "undefined" &&
      document.activeElement instanceof HTMLElement &&
      document.activeElement !== document.body
    ) {
      previousFocusRef.current = document.activeElement
    }
  }, [previousFocusRef])

  return null
}

export function useOverlayContent({
  dir,
  onCloseAutoFocus,
}: {
  dir?: "ltr" | "rtl"
  onCloseAutoFocus?: (event: Event) => void
}) {
  const { t } = useTranslation()
  const contextDir = DirectionPrimitive.useDirection(dir)
  const resolvedDir =
    dir ??
    (contextDir === "rtl"
      ? "rtl"
      : typeof document !== "undefined" && document.documentElement.dir === "rtl"
        ? "rtl"
        : undefined)

  const previousFocusRef = React.useRef<HTMLElement | null>(null)

  const handleCloseAutoFocus = React.useCallback(
    (event: Event) => {
      onCloseAutoFocus?.(event)
      if (event.defaultPrevented) {
        return
      }
      const target = previousFocusRef.current
      if (target && target.isConnected && target !== document.body) {
        event.preventDefault()
        target.focus()
      }
    },
    [onCloseAutoFocus],
  )

  return {
    resolvedDir,
    closeLabel: t("common.close", { defaultValue: "Close" }),
    previousFocusRef,
    handleCloseAutoFocus,
  }
}
