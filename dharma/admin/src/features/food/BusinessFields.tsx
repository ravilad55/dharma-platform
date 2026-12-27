import { Fragment, type ReactNode } from "react";

import type { ContactValues, NamesValues } from "./rules";

interface FieldProps<TName> {
  name: TName;
  label: string;
  required?: boolean;
  type?: string;
  helperText?: string;
}

const nameFields: FieldProps<keyof NamesValues>[] = [
  { name: "legalName", label: "Legal name", required: true, helperText: "The registered company." },
  {
    name: "displayName",
    label: "Display name",
    required: true,
    helperText: "As customers know the business.",
  },
];

const contactFields: FieldProps<keyof ContactValues>[] = [
  {
    name: "contactPhone",
    label: "Contact phone",
    required: true,
    type: "tel",
    helperText: "With country code, for example +919876543210.",
  },
  { name: "contactEmail", label: "Contact email", type: "email", helperText: "Optional." },
  { name: "gstin", label: "GSTIN", helperText: "Optional. 15 letters and digits." },
];

/** The same fields for an application and for a correction; the form that owns them renders each one. */
export function BusinessNameFields({
  children,
}: {
  children: (props: FieldProps<keyof NamesValues>) => ReactNode;
}) {
  return nameFields.map((field) => <Fragment key={field.name}>{children(field)}</Fragment>);
}

export function BusinessContactFields({
  children,
}: {
  children: (props: FieldProps<keyof ContactValues>) => ReactNode;
}) {
  return contactFields.map((field) => <Fragment key={field.name}>{children(field)}</Fragment>);
}
