import type { TFunction } from 'i18next';
import { useId } from 'react';
import type { ConversionQuestion } from '@/shared/contracts/generated';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Card, CardContent } from '@/shared/ui/card';
import { Label } from '@/shared/ui/label';
import { RadioGroup, RadioGroupItem } from '@/shared/ui/radio-group';

interface QuestionCardProps {
  question: ConversionQuestion;
  selected?: string;
  answer?: string;
  disabled: boolean;
  t: TFunction;
  onSelect: (option: string) => void;
  onSubmit: (option: string) => void;
}

export function QuestionCard({ question, selected, answer, disabled, t, onSelect, onSubmit }: QuestionCardProps) {
  const id = useId();
  const canSubmit = !disabled && !answer && question.options.some((option) => option.id === selected);
  const orderedOptions = [...question.options].sort((a, b) => {
    const aRec = a.id === question.recommendedOptionId ? 0 : 1;
    const bRec = b.id === question.recommendedOptionId ? 0 : 1;
    return aRec - bRec;
  });

  return (
    <Card className="min-w-0 py-3">
      <CardContent className="space-y-3 px-3">
        <h3 id={id} className="font-semibold break-words"><bdi dir="auto">{question.prompt}</bdi></h3>
        {(question.evidenceIds.length > 0 || question.uncertainty) && (
          <div className="space-y-1 text-sm text-muted-foreground">
            <div className="flex flex-wrap gap-1">
              {question.evidenceIds.map((evidence) => <Badge key={evidence} variant="outline"><bdi dir="auto">{evidence}</bdi></Badge>)}
            </div>
            {question.uncertainty && <p><bdi dir="auto">{question.uncertainty}</bdi></p>}
          </div>
        )}
        <RadioGroup aria-labelledby={id} value={answer ?? selected ?? ''} disabled={disabled || Boolean(answer)}
          onValueChange={onSelect}>
          {orderedOptions.map((option, index) => {
            const recommended = question.recommendedOptionId === option.id;
            const optionId = `${id}-option-${index}`;
            return (
              <div key={option.id} className="flex items-start gap-2 rounded-md border border-border p-2">
                <RadioGroupItem id={optionId} value={option.id}
                  aria-describedby={recommended ? `${id}-rationale` : undefined} />
                <div className="min-w-0 space-y-1">
                  <Label htmlFor={optionId} className="flex flex-wrap">
                    <bdi dir="auto">{option.label}</bdi>
                    {recommended && <Badge variant="secondary">{t('guided.recommended')}</Badge>}
                  </Label>
                  {recommended && <p id={`${id}-rationale`} className="text-sm text-muted-foreground"><bdi dir="auto">{question.rationale}</bdi></p>}
                </div>
              </div>
            );
          })}
        </RadioGroup>
        {!answer && <Button type="button" disabled={!canSubmit} onClick={() => {
          if (canSubmit && selected) onSubmit(selected);
        }}>{t('guided.submitAnswer')}</Button>}
      </CardContent>
    </Card>
  );
}
