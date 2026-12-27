import ArrowDownwardIcon from "@mui/icons-material/ArrowDownward";
import ArrowUpwardIcon from "@mui/icons-material/ArrowUpward";
import IconButton from "@mui/material/IconButton";
import { type RefObject, useRef } from "react";

/**
 * Moves one entry of a list, also with the keyboard. The browser forgets the focus when an element is
 * moved in the page, so it is put back: on the same button, or on the other one at the end of the list.
 */
export function MoveButtons({
  name,
  index,
  count,
  onMove,
}: {
  /** What is moved, for the accessible names. */
  name: string;
  index: number;
  count: number;
  onMove: (from: number, to: number) => void;
}) {
  const up = useRef<HTMLButtonElement>(null);
  const down = useRef<HTMLButtonElement>(null);
  const move = (to: number, same: RefObject<HTMLButtonElement | null>) => {
    onMove(index, to);
    const atTheEnd = to === 0 || to === count - 1;
    const next = !atTheEnd ? same : to === 0 ? down : up;
    setTimeout(() => next.current?.focus(), 0);
  };
  return (
    <>
      <IconButton
        ref={up}
        aria-label={`Move ${name} up`}
        disabled={index === 0}
        onClick={() => move(index - 1, up)}
      >
        <ArrowUpwardIcon fontSize="small" />
      </IconButton>
      <IconButton
        ref={down}
        aria-label={`Move ${name} down`}
        disabled={index === count - 1}
        onClick={() => move(index + 1, down)}
      >
        <ArrowDownwardIcon fontSize="small" />
      </IconButton>
    </>
  );
}
