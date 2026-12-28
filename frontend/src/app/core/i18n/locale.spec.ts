import { russian } from './ru';
import { prepareLanguage, setLanguage, t } from './locale';

describe('Russian interface translations', () => {
  it('preserves substitution fields, numeric values, currency and navigation symbols', () => {
    const tokens = (text: string) =>
      (text.match(/\{\d+\}|[+−-]?\d+(?:[.,]\d+)?|[₴№×%←→↗↪↓↑]|грн/gu) ?? []).sort();
    const errors = Object.entries(russian).flatMap(([source, translation]) => {
      if (!translation.trim() || /[ІіЇїЄєҐґ]|[XХ]{10,}|(?<!\p{L})руб\./iu.test(translation)) {
        return [source];
      }
      return tokens(source).join('|') === tokens(translation).join('|') ? [] : [source];
    });
    expect(errors).toEqual([]);
  });

  it('preserves user-provided values when formatting translated messages', async () => {
    await prepareLanguage('ru');
    setLanguage('ru');
    try {
      expect(t('Замовлення: {0}', 'Тестове авто №17')).toBe('Заказ: Тестове авто №17');
    } finally {
      setLanguage('uk');
    }
  });
});
