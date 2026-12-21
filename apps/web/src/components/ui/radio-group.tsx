"use client"

import * as React from "react"
import { RadioGroup as RadioGroupPrimitive } from "@base-ui/react/radio-group"
import { Radio as RadioPrimitive } from "@base-ui/react/radio"
import { cn } from "cn"

function RadioGroup({ className, ...props }: RadioGroupPrimitive.Props) {
  return <RadioGroupPrimitive data-slot="radio-group" className={cn("grid gap-2", className)} {...props} />
}

interface RadioCardProps extends Omit<RadioPrimitive.Root.Props, "children"> {
  label: React.ReactNode
  description?: React.ReactNode
}

/**
 * One option of a radio group drawn as a selectable row: a custom dot, the label and an optional line under it.
 * The whole row is the hit area; the checked row takes the brand tint.
 */
function RadioCard({ label, description, className, ...props }: RadioCardProps) {
  const id = React.useId()
  return (
    <RadioPrimitive.Root
      data-slot="radio-card"
      aria-labelledby={`${id}-label`}
      aria-describedby={description ? `${id}-description` : undefined}
      className={cn(
        "group/radio flex cursor-pointer items-start gap-3 rounded-md border bg-card px-3 py-2.5 text-left text-sm transition-colors outline-none not-data-checked:hover:bg-muted/60 focus-visible:ring-3 focus-visible:ring-ring/50 data-checked:border-primary/60 data-checked:bg-primary-soft data-disabled:cursor-not-allowed data-disabled:opacity-50",
        className
      )}
      {...props}
    >
      <span
        aria-hidden
        className="mt-0.5 grid size-4 shrink-0 place-items-center rounded-full border border-input bg-background transition-colors group-data-checked/radio:border-primary"
      >
        <RadioPrimitive.Indicator className="size-2 rounded-full bg-primary" />
      </span>
      <span className="min-w-0">
        <span id={`${id}-label`} className="block font-medium">{label}</span>
        {description && <span id={`${id}-description`} className="mt-0.5 block text-[13px] text-muted-foreground">{description}</span>}
      </span>
    </RadioPrimitive.Root>
  )
}

export { RadioGroup, RadioCard }
