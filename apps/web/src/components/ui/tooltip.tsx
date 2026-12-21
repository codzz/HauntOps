"use client"

import * as React from "react"
import { Tooltip as TooltipPrimitive } from "@base-ui/react/tooltip"
import { cn } from "cn"

interface HintProps {
  /** What the tooltip says. Keep it to one short sentence. */
  label: React.ReactNode
  /**
   * The element the tooltip describes. Give it `tabIndex={0}` when the tooltip carries information the page does
   * not show (truncated text); a supplementary hint inside a link (an exact time) may stay hover-only.
   */
  children: React.ReactElement
  side?: "top" | "bottom" | "left" | "right"
  className?: string
}

/**
 * A designed tooltip in place of the browser's `title` attribute, which renders late, in the system font and
 * not at all on touch or keyboard focus. The trigger keeps its own element; the popup is a small dark label.
 */
function Hint({ label, children, side = "top", className }: HintProps) {
  return (
    <TooltipPrimitive.Root>
      <TooltipPrimitive.Trigger delay={250} render={children} />
      <TooltipPrimitive.Portal>
        <TooltipPrimitive.Positioner side={side} sideOffset={6} className="isolate z-50">
          <TooltipPrimitive.Popup
            data-slot="tooltip"
            className={cn(
              "max-w-64 origin-(--transform-origin) rounded-md bg-foreground px-2 py-1 text-xs leading-snug font-medium text-background shadow-sm duration-100 data-open:animate-in data-open:fade-in-0 data-open:zoom-in-95 data-closed:animate-out data-closed:fade-out-0",
              className
            )}
          >
            {label}
          </TooltipPrimitive.Popup>
        </TooltipPrimitive.Positioner>
      </TooltipPrimitive.Portal>
    </TooltipPrimitive.Root>
  )
}

export { Hint }
