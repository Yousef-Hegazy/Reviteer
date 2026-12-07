import type { TFunction } from 'i18next';
import { useId, useState, type Ref } from 'react';
import { Check, ChevronDown } from 'lucide-react';
import type { ConversionQuestion, ConversionQuestionOption } from '@/shared/contracts/generated';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Input } from '@/shared/ui/input';
import { Label } from '@/shared/ui/label';
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/shared/ui/collapsible';

interface QuestionCardProps {
  question: ConversionQuestion;
  selected?: string;
  answer?: string;
  disabled: boolean;
  t: TFunction;
  onSelect: (option: string) => void;
  /** Called on the same click as onSelect: a chip is a one-step answer. */
  onSubmit: (option: string) => void;
  /** Answer in the user's own words (max 600 chars); the host asks the AI for proposals the user then confirms. */
  onSubmitText?: (text: string) => void;
  focusHeading?: boolean;
  headingRef?: Ref<HTMLHeadingElement>;
  /** Attached to the chip group so callers can scroll the next action into view. */
  actionsRef?: Ref<HTMLDivElement>;
}

export const OWN_WORDS_LIMIT = 600;

/** What the option builds, from the model's own target fields (category / family / text disposition). */
export function optionTarget(option: ConversionQuestionOption): string {
  if (option.targetCategory) return option.targetFamily ? `${option.targetCategory} / ${option.targetFamily}` : option.targetCategory;
  return option.targetDisposition ?? option.targetFamily ?? '';
}

/** One short consequence line per option, derived from the option's contract action, effect and target. */
function consequence(option: ConversionQuestionOption, t: TFunction): string {
  if (option.action === 'Verify' || option.action === 'Wait' || option.action === 'Defer' ||
    option.action === 'ProposePartialExport') return t(`guided.consequence.${option.action}`);
  const target = optionTarget(option);
  if (target && option.effect === 'ChangeMapping') return t('guided.consequenceTarget.ChangeMapping', { target });
  return t(`guided.consequence.${option.effect}`);
}

export function QuestionCard({
  question, selected, answer, disabled, t, onSelect, onSubmit, onSubmitText, focusHeading, headingRef, actionsRef,
}: QuestionCardProps) {
  const id = useId();
  const [ownWords, setOwnWords] = useState(false);
  const [text, setText] = useState('');
  const chosen = answer ?? selected;
  const locked = disabled || Boolean(answer);
  const orderedOptions = [...question.options].sort((a, b) => {
    const aRec = a.id === question.recommendedOptionId ? 0 : 1;
    const bRec = b.id === question.recommendedOptionId ? 0 : 1;
    return aRec - bRec;
  });
  const hasWhy = question.evidenceIds.length > 0 || Boolean(question.uncertainty) || Boolean(question.rationale);

  function highlight(evidence: string) {
    const store = useViewportStore.getState();
    store.select(evidence);
    store.hover(evidence);
  }

  return (
    <div className="flex min-w-0 max-w-[92%] flex-col gap-2 rounded-2xl rounded-ss-sm border border-border bg-card p-3 text-card-foreground">
      <h3 id={id} ref={headingRef} tabIndex={focusHeading ? -1 : undefined}
        className="font-semibold break-words focus:outline-none focus-visible:ring-2 focus-visible:ring-ring">
        <bdi>{question.prompt}</bdi>
      </h3>
      {hasWhy && (
        <Collapsible>
          <CollapsibleTrigger asChild>
            <Button type="button" variant="link" size="xs" className="group h-auto px-0">
              {t('guided.whyAsked')}
              <ChevronDown className="size-3.5 group-data-[state=open]:rotate-180" aria-hidden="true" />
            </Button>
          </CollapsibleTrigger>
          <CollapsibleContent className="space-y-2 pt-1 text-sm text-muted-foreground">
            {question.rationale && <p><bdi>{question.rationale}</bdi></p>}
            {question.uncertainty && <p><bdi>{question.uncertainty}</bdi></p>}
            {question.evidenceIds.length > 0 && (
              <div className="flex flex-wrap items-center gap-1">
                <span>{t('guided.evidenceLabel')}</span>
                {question.evidenceIds.map((evidence) => (
                  <Button key={evidence} type="button" variant="outline" size="xs" onClick={() => highlight(evidence)}
                    aria-label={t('guided.showInViewer', { name: evidence })}>
                    <bdi>{evidence}</bdi>
                  </Button>
                ))}
              </div>
            )}
          </CollapsibleContent>
        </Collapsible>
      )}
      <div ref={actionsRef} role="group" aria-labelledby={id} className="flex flex-col gap-2">
        {orderedOptions.map((option) => {
          const recommended = question.recommendedOptionId === option.id;
          const isChosen = chosen === option.id;
          return (
            <div key={option.id} className="space-y-0.5">
              <Button type="button" variant={isChosen ? 'default' : 'outline'} size="sm" aria-pressed={isChosen}
                aria-disabled={locked || undefined}
                className="h-auto max-w-full justify-start whitespace-normal py-1.5 text-start"
                onClick={() => {
                  if (locked) return;
                  onSelect(option.id);
                  onSubmit(option.id);
                }}>
                {isChosen && answer && <Check className="size-3.5 shrink-0" aria-hidden="true" />}
                <bdi>{option.label}</bdi>
                {recommended && <Badge variant="secondary">{t('guided.recommended')}</Badge>}
              </Button>
              <p className="ps-1 text-xs text-muted-foreground">
                <bdi>{option.verificationTask || consequence(option, t)}</bdi>
              </p>
            </div>
          );
        })}
      </div>
      {onSubmitText && !answer && (ownWords ? (
          <form className="space-y-1" onSubmit={(event) => {
            event.preventDefault();
            const value = text.trim();
            if (locked || !value) return;
            onSubmitText(value);
          }}>
            <Label htmlFor={`${id}-own`} className="text-xs">{t('guided.ownWords.label')}</Label>
            <div className="flex items-center gap-2">
              <Input id={`${id}-own`} dir="auto" value={text} maxLength={OWN_WORDS_LIMIT} disabled={locked}
                placeholder={t('guided.ownWords.placeholder')} onChange={(event) => setText(event.target.value)} />
              <Button type="submit" size="sm" disabled={locked || text.trim().length === 0}>{t('guided.ownWords.send')}</Button>
            </div>
            <p className="ps-1 text-xs text-muted-foreground">{t('guided.ownWords.hint', { max: OWN_WORDS_LIMIT })}</p>
          </form>
        ) : (
          <Button type="button" variant="ghost" size="sm" className="justify-start" aria-disabled={locked || undefined}
            onClick={() => { if (!locked) setOwnWords(true); }}>
            {t('guided.ownWords.button')}
          </Button>
      ))}
      {!answer && disabled && <p className="text-xs text-muted-foreground" role="note">{t('guided.answerUnavailable')}</p>}
    </div>
  );
}
