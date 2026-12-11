// The app's controls, in the shadcn pattern: our own source over React Aria.
import { Button as AriaButton, type ButtonProps, FieldError, Input, type InputProps, Label, Text, TextField, type TextFieldProps, Tooltip, TooltipTrigger } from 'react-aria-components'
import { WarningCircle } from '@phosphor-icons/react'
import { type ReactNode, useRef } from 'react'
import { enter, refuse, useGSAP } from './motion'

const size = 'min-h-9 pointer-coarse:min-h-11 rounded-[4px]'

export function Button({ variant = 'primary', className = '', ...props }: ButtonProps & { variant?: 'primary' | 'quiet'; className?: string }) {
  const look = variant === 'primary'
    ? 'bg-primary text-on-primary data-hovered:bg-primary-hover data-pressed:bg-primary-hover'
    : 'border border-field text-ink data-hovered:bg-panel data-pressed:bg-line'
  return <AriaButton {...props} className={`${size} ${look} cursor-pointer px-4 font-medium data-pending:opacity-70 data-disabled:opacity-50 ${className}`} />
}

/** A row action as an icon. The label names the row for a screen reader; the tip names the action. */
export function IconButton({ label, tip, icon, ...props }: ButtonProps & { label: string; tip: string; icon: ReactNode }) {
  return (
    <TooltipTrigger delay={300}>
      <AriaButton {...props} aria-label={label}
        className="inline-flex size-9 pointer-coarse:size-11 cursor-pointer items-center justify-center rounded-[4px] text-muted data-hovered:bg-panel data-hovered:text-ink data-pressed:bg-line data-disabled:opacity-50">
        {icon}
      </AriaButton>
      <Tooltip offset={4} className="rounded-[4px] bg-ink px-2 py-1 text-sm text-page">{tip}</Tooltip>
    </TooltipTrigger>
  )
}

export function Field({ label, hint, input, error, ...props }: TextFieldProps & { label: string; hint?: string; input?: InputProps; error?: string }) {
  return (
    <TextField {...props} isInvalid={!!error || props.isInvalid} className="flex flex-col gap-1">
      <Label className="font-medium">{label}</Label>
      <Input {...input} className={`${size} border border-field bg-page px-3 text-base data-invalid:border-error`} />
      {hint && <Text slot="description" className="text-muted text-sm">{hint}</Text>}
      <FieldError className="text-error text-sm">{error}</FieldError>
    </TextField>
  )
}

/** A problem with the whole form or screen, announced when it appears. */
export function Problem({ children }: { children?: string }) {
  const box = useRef<HTMLDivElement>(null)
  useGSAP(() => {
    if (!children) return
    enter(box.current, { y: -4 })
    refuse(box.current)
  }, { dependencies: [children] })
  return <div ref={box} role="alert" className="text-error font-medium empty:sr-only">{children && <><WarningCircle size={18} aria-hidden className="mr-1 inline align-text-bottom" />{children}</>}</div>
}
