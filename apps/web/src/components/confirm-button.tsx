"use client";

import { useRef, useState, type ComponentProps, type ReactNode } from "react";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";

/**
 * A button for an action that asks first. The trigger keeps its own label and icon; the dialog says what
 * happens and confirms with the same verb. Focus starts on Cancel. Nothing runs until the confirm button is pressed.
 * The confirm button is destructive by default; pass `confirmVariant` for actions that are not destructive.
 */
export function ConfirmButton({
  children, title, description, confirmLabel, confirmIcon, onConfirm,
  variant = "outline", size = "sm", confirmVariant = "destructive", disabled, className,
}: {
  children: ReactNode;
  title: string;
  description: ReactNode;
  confirmLabel: string;
  confirmIcon: ReactNode;
  onConfirm: () => void;
  variant?: ComponentProps<typeof Button>["variant"];
  confirmVariant?: ComponentProps<typeof Button>["variant"];
  size?: ComponentProps<typeof Button>["size"];
  disabled?: boolean;
  className?: string;
}) {
  const [open, setOpen] = useState(false);
  const cancelRef = useRef<HTMLButtonElement>(null);
  return (
    <AlertDialog open={open} onOpenChange={setOpen}>
      <AlertDialogTrigger render={<Button type="button" variant={variant} size={size} disabled={disabled} className={className} />}>
        {children}
      </AlertDialogTrigger>
      <AlertDialogContent initialFocus={cancelRef}>
        <AlertDialogHeader>
          <AlertDialogTitle>{title}</AlertDialogTitle>
          <AlertDialogDescription>{description}</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel ref={cancelRef}>Cancel</AlertDialogCancel>
          <AlertDialogAction variant={confirmVariant} onClick={() => { setOpen(false); onConfirm(); }}>
            {confirmIcon}
            {confirmLabel}
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}
