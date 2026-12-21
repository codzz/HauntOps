"use client";

import { Hint } from "@/components/ui/tooltip";
import { useRef, useState } from "react";
import { CalendarDays, Clock, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Calendar } from "@/components/ui/calendar";
import { Input } from "@/components/ui/input";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover";
import { formatLocalDate, parseTime, splitLocalDateTime } from "@/lib/local-time";

export { formatLocalDate, parseTime } from "@/lib/local-time";

const TIME_ERROR = "Enter the time as HH:MM, for example 14:30.";
const DATE_ERROR = "Pick a date for this time.";

const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: "medium" });

export interface DateTimeChange {
  /** A local `YYYY-MM-DDTHH:MM` string, or `""` when nothing complete is entered. */
  value: string;
  /** A client-side message when only part of the start time is usable, otherwise `null`. */
  error: string | null;
}

/**
 * A local start time: a date picked from a calendar popover and a 24-hour HH:MM text field. Produces the same
 * offset-free `YYYY-MM-DDTHH:MM` string the browser's local date-time input did, so `new Date(value)` reads it as local time.
 * `value` seeds the parts once; afterwards the field owns them and reports every change through `onChange`.
 */
export function DateTimeField({ id, value, onChange, invalid }: {
  id: string;
  value: string;
  onChange: (change: DateTimeChange) => void;
  invalid?: boolean;
}) {
  const [initial] = useState(() => splitLocalDateTime(value));
  const [date, setDate] = useState<Date | undefined>(initial.date);
  const [time, setTime] = useState(initial.time);
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState(false);
  const timeRef = useRef<HTMLInputElement>(null);
  const picked = useRef(false);

  const today = new Date();
  today.setHours(0, 0, 0, 0);
  const tenYearsAgo = new Date(today);
  tenYearsAgo.setFullYear(today.getFullYear() - 10);

  function emit(nextDate: Date | undefined, nextTime: string) {
    const parsed = parseTime(nextTime);
    let next: DateTimeChange = { value: "", error: null };
    if (!nextDate && nextTime.trim()) next = { value: "", error: DATE_ERROR };
    else if (nextDate && !parsed) next = { value: "", error: TIME_ERROR };
    else if (nextDate && parsed) next = { value: `${formatLocalDate(nextDate)}T${parsed}`, error: null };
    setError(next.error);
    onChange(next);
  }

  function clear() {
    setDate(undefined);
    setTime("");
    setError(null);
    onChange({ value: "", error: null });
  }

  const timeInvalid = error === TIME_ERROR;

  return (
    // One 32px row. The date trigger takes the space the time field and the clear button leave, so the row fits the
    // half-width form column (about 275px) without wrapping.
    <div className="flex items-center gap-1.5">
      <Popover open={open} onOpenChange={(next) => { if (next) picked.current = false; setOpen(next); }}>
        <PopoverTrigger
          id={id}
          aria-invalid={(invalid && !timeInvalid) || undefined}
          render={<Button variant="outline" className="min-w-0 flex-1 justify-start pl-2.5 font-normal" />}
        >
          <CalendarDays aria-hidden strokeWidth={1.75} className="text-muted-foreground" />
          <span className={date ? "truncate" : "truncate text-muted-foreground"}>{date ? dateFormat.format(date) : "Pick a date"}</span>
        </PopoverTrigger>
        <PopoverContent className="w-auto p-2" align="start" finalFocus={() => (picked.current ? timeRef.current : true)}>
          <Calendar
            mode="single"
            selected={date}
            onSelect={(d) => {
              picked.current = true;
              setDate(d);
              setOpen(false);
              emit(d, time);
            }}
            defaultMonth={date ?? today}
            startMonth={tenYearsAgo}
            endMonth={today}
            disabled={{ after: today, before: tenYearsAgo }}
          />
        </PopoverContent>
      </Popover>
      <div className="relative shrink-0">
        <Clock aria-hidden strokeWidth={1.75} className="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-muted-foreground" />
        <Input
          ref={timeRef}
          aria-label="Start time (24-hour, HH:MM)"
          placeholder="HH:MM"
          inputMode="text"
          autoComplete="off"
          className="w-24 pl-8 tabular-nums"
          value={time}
          aria-invalid={timeInvalid || undefined}
          onChange={(e) => { setTime(e.target.value); emit(date, e.target.value); }}
          onBlur={() => {
            const parsed = parseTime(time);
            if (parsed && parsed !== time) setTime(parsed);
            emit(date, parsed ?? time);
          }}
        />
      </div>
      {(date || time) && (
        <Hint label="Clear start time">
          <Button type="button" variant="ghost" size="icon-sm" aria-label="Clear start time" onClick={clear}>
            <X aria-hidden strokeWidth={1.75} />
          </Button>
        </Hint>
      )}
    </div>
  );
}
