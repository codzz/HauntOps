import * as React from "react"
import Link from "next/link"
import { cn } from "cn"

import { Button, buttonVariants } from "@/components/ui/button"
import { ChevronLeftIcon, ChevronRightIcon, MoreHorizontalIcon } from "lucide-react"

// Restyled to design "Visual design rules": lists page with previous and next icon buttons in the table panel's
// footer strip. Numbered pages, ellipses and centred layouts are not used; PaginationLink and PaginationEllipsis
// stay in the file from the shadcn source but no list renders them.

function Pagination({ className, ...props }: React.ComponentProps<"nav">) {
  return (
    <nav
      aria-label="Pagination"
      data-slot="pagination"
      className={cn("flex", className)}
      {...props}
    />
  )
}

function PaginationContent({ className, ...props }: React.ComponentProps<"ul">) {
  return (
    <ul
      data-slot="pagination-content"
      className={cn("flex items-center gap-0.5", className)}
      {...props}
    />
  )
}

function PaginationItem({ ...props }: React.ComponentProps<"li">) {
  return <li data-slot="pagination-item" {...props} />
}

type PaginationLinkProps = {
  isActive?: boolean
} & Pick<React.ComponentProps<typeof Button>, "size"> &
  React.ComponentProps<"a">

function PaginationLink({ className, isActive, size = "icon", ...props }: PaginationLinkProps) {
  return (
    <Button
      variant={isActive ? "outline" : "ghost"}
      size={size}
      className={cn(className)}
      nativeButton={false}
      render={
        <a
          aria-current={isActive ? "page" : undefined}
          data-slot="pagination-link"
          data-active={isActive}
          {...props}
        />
      }
    />
  )
}

type PaginationStepProps = Omit<React.ComponentProps<typeof Link>, "href" | "children"> & {
  /** Where the button goes. Without it the button renders disabled (`aria-disabled`, no href). */
  href?: string
}

/** An icon-only ghost link to the previous or next page, with the name in `aria-label` and `title`. */
function PaginationStep({
  href,
  label,
  icon: Icon,
  className,
  ...props
}: PaginationStepProps & { label: string; icon: typeof ChevronLeftIcon }) {
  const classes = cn(buttonVariants({ variant: "ghost", size: "icon-sm" }), className)
  const icon = <Icon aria-hidden strokeWidth={1.75} />
  if (!href) {
    return (
      <span
        role="link"
        aria-disabled="true"
        aria-label={label}
        title={label}
        data-slot="button"
        className={cn(classes, "pointer-events-none opacity-50")}
      >
        {icon}
      </span>
    )
  }
  return (
    <Link href={href} aria-label={label} title={label} data-slot="button" className={classes} {...props}>
      {icon}
    </Link>
  )
}

function PaginationPrevious(props: PaginationStepProps) {
  return <PaginationStep label="Previous page" icon={ChevronLeftIcon} {...props} />
}

function PaginationNext(props: PaginationStepProps) {
  return <PaginationStep label="Next page" icon={ChevronRightIcon} {...props} />
}

function PaginationEllipsis({ className, ...props }: React.ComponentProps<"span">) {
  return (
    <span
      aria-hidden
      data-slot="pagination-ellipsis"
      className={cn(
        "flex size-8 items-center justify-center [&_svg:not([class*='size-'])]:size-4",
        className
      )}
      {...props}
    >
      <MoreHorizontalIcon strokeWidth={1.75} />
      <span className="sr-only">More pages</span>
    </span>
  )
}

export {
  Pagination,
  PaginationContent,
  PaginationEllipsis,
  PaginationItem,
  PaginationLink,
  PaginationNext,
  PaginationPrevious,
}
