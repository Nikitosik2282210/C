using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LibraryProject
{

    // 0. ВЛАСНІ ВИНЯТКИ ПРЕДМЕТНОЇ ОБЛАСТІ (ПР №3)

    // Базовий виняток предметної області: порушення бізнес-правил
    public class DomainException : Exception
    {
        public DomainException(string message) : base(message) { }
    }

    // Помилка валідації даних (порожня назва, від'ємна кількість сторінок тощо)
    public class ValidationException : DomainException
    {
        public string PropertyName { get; }

        public ValidationException(string propertyName, string message) : base(message)
        {
            PropertyName = propertyName;
        }
    }

    // Сутність (читача / матеріал) не знайдено
    public class EntityNotFoundException : DomainException
    {
        public string EntityName { get; }
        public int EntityId { get; }

        public EntityNotFoundException(string entityName, int entityId)
            : base($"{entityName} з ID {entityId} не знайдено.")
        {
            EntityName = entityName;
            EntityId = entityId;
        }
    }

    // Порушення бізнес-правила: матеріал уже виданий
    public class ItemNotAvailableException : DomainException
    {
        public int ItemId { get; }

        public ItemNotAvailableException(int itemId)
            : base($"Матеріал з ID {itemId} вже виданий іншому читачу!")
        {
            ItemId = itemId;
        }
    }

    // Об'єкт результату операції (fault-tolerant підхід)
    public class Result<T>
    {
        private readonly T _value;

        public bool IsSuccess { get; }
        public bool IsFailure => !IsSuccess;
        public string Error { get; }

        public T Value
        {
            get
            {
                if (IsFailure)
                    throw new InvalidOperationException("Неможливо отримати значення невдалого результату.");
                return _value;
            }
        }

        private Result(bool isSuccess, T value, string error)
        {
            IsSuccess = isSuccess;
            _value = value;
            Error = error;
        }

        public static Result<T> Success(T value) => new Result<T>(true, value, null);
        public static Result<T> Failure(string error) => new Result<T>(false, default(T), error);
    }


    // 1. СТАТИЧНІ ІНФРАСТРУКТУРНІ КОМПОНЕНТИ

    public static class IdGenerator
    {
        private static int _currentId = 0;
        // Interlocked робить інкремент атомарним: ID не повторюються, навіть якщо виклики йдуть з різних потоків
        public static int GetNextId() => Interlocked.Increment(ref _currentId);
    }

    public static class Validator
    {
        public static void EnsurePositive(int value, string propertyName)
        {
            if (value <= 0)
                throw new ValidationException(propertyName, $"{propertyName} має бути більшою за 0.");
        }

        public static void EnsureNotEmpty(string value, string propertyName)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ValidationException(propertyName, $"{propertyName} не може бути порожнім.");
        }
    }

    // 2. БАЗОВІ ТА ДОМЕННІ КЛАСИ

    public abstract class Entity
    {
        public int Id { get; set; }
    }

    public class LibraryItem : Entity
    {
        private string _title;
        public string Title
        {
            get => _title;
            set
            {
                Validator.EnsureNotEmpty(value, "Назва");
                _title = value;
            }
        }
        public bool IsAvailable { get; set; } = true;

        public virtual string GetInfo()
        {
            return $"[ID: {Id}] Назва: '{Title}'";
        }
    }

    public class Book : LibraryItem
    {
        public string Author { get; private set; }
        private int _pages;
        public int Pages
        {
            get => _pages;
            set
            {
                Validator.EnsurePositive(value, "Кількість сторінок");
                _pages = value;
            }
        }

        public Book(string title, string author, int pages)
        {
            Validator.EnsureNotEmpty(author, "Автор");
            Title = title;
            Author = author;
            Pages = pages;
        }

        public override string GetInfo() => $"КНИГА -> {base.GetInfo()}, Автор: {Author}, Сторінок: {Pages}";
    }

    public class Magazine : LibraryItem
    {
        private int _issueNumber;
        public int IssueNumber
        {
            get => _issueNumber;
            set
            {
                Validator.EnsurePositive(value, "Номер випуску");
                _issueNumber = value;
            }
        }

        public Magazine(string title, int issueNumber)
        {
            Title = title;
            IssueNumber = issueNumber;
        }

        public override string GetInfo() => $"ЖУРНАЛ -> {base.GetInfo()}, Випуск №{IssueNumber}";
    }

    public class Reader : Entity
    {
        private string _name;
        public string Name
        {
            get => _name;
            set
            {
                Validator.EnsureNotEmpty(value, "Ім'я читача");
                _name = value;
            }
        }
    }

    public class Loan : Entity
    {
        public int ItemId { get; set; }
        public int ReaderId { get; set; }
        public DateTime IssueDate { get; set; }
    }


    // 3. УЗАГАЛЬНЕНИЙ РЕПОЗИТОРІЙ (GENERICS)

    // Інтерфейс-контракт сховища сутностей (ПР №5): сервіс залежить від контракту, а не від реалізації
    public interface IRepository<T> where T : Entity
    {
        void Add(T item);
        T GetById(int id);
        IEnumerable<T> GetAll();
        IEnumerable<T> Find(Predicate<T> predicate);
    }

    // Власна колекція сутностей з підтримкою foreach (ПР №5)
    public class EntityCollection<T> : IEnumerable<T> where T : Entity
    {
        private readonly List<T> _items = new List<T>();

        public int Count => _items.Count;

        public void Add(T item)
        {
            if (item == null)
                throw new ArgumentNullException(nameof(item));

            _items.Add(item);
        }

        // Пошук за ID: повертає null, якщо елемента немає
        public T GetById(int id)
        {
            foreach (var item in _items)
            {
                if (item.Id == id)
                    return item;
            }
            return null;
        }

        // Фільтрація з відкладеним виконанням: елементи віддаються по одному через yield return.
        // Перевірку аргументу робимо тут, а не в ітераторі, щоб помилка виникла одразу, а не під час foreach.
        public IEnumerable<T> Filter(Predicate<T> predicate)
        {
            if (predicate == null)
                throw new ArgumentNullException(nameof(predicate));

            return FilterIterator(predicate);
        }

        private IEnumerable<T> FilterIterator(Predicate<T> predicate)
        {
            foreach (var item in _items)
            {
                if (predicate(item))
                    yield return item;
            }
        }

        // Другий ітератор: перебір у зворотному порядку (від останнього доданого)
        public IEnumerable<T> Reversed()
        {
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                yield return _items[i];
            }
        }

        // Ітератор на основі yield return: ручна реалізація IEnumerator<T> не потрібна
        public IEnumerator<T> GetEnumerator()
        {
            foreach (var item in _items)
            {
                yield return item;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public class Repository<T> : IRepository<T> where T : Entity
    {
        // Основне сховище — власна колекція
        private readonly EntityCollection<T> _items = new EntityCollection<T>();

        public void Add(T item)
        {
            if (item.Id == 0)
            {
                item.Id = IdGenerator.GetNextId();
            }
            _items.Add(item);
        }

        public T GetById(int id)
        {
            return _items.GetById(id);
        }

        public IEnumerable<T> GetAll()
        {
            return _items;
        }

        public IEnumerable<T> Find(Predicate<T> predicate)
        {
            return _items.Filter(predicate);
        }
    }


    // 3.1 АРГУМЕНТИ ПОДІЙ (ПР №4)

    public class ItemAddedEventArgs : EventArgs
    {
        public LibraryItem Item { get; }

        public ItemAddedEventArgs(LibraryItem item)
        {
            Item = item;
        }
    }

    public class ItemBorrowedEventArgs : EventArgs
    {
        public LibraryItem Item { get; }
        public Reader Reader { get; }
        public Loan Loan { get; }

        public ItemBorrowedEventArgs(LibraryItem item, Reader reader, Loan loan)
        {
            Item = item;
            Reader = reader;
            Loan = loan;
        }
    }


    public class ReaderAddedEventArgs : EventArgs
    {
        public Reader Reader { get; }

        public ReaderAddedEventArgs(Reader reader)
        {
            Reader = reader;
        }
    }

    // Порушення правила предметної області (наприклад, видача вже виданого матеріалу)
    public class RuleViolatedEventArgs : EventArgs
    {
        public string Operation { get; }
        public DomainException Exception { get; }

        public RuleViolatedEventArgs(string operation, DomainException exception)
        {
            Operation = operation;
            Exception = exception;
        }
    }


    // 4. СЕРВІСНИЙ ШАР ТА ГОЛОВНА ПРОГРАМА

    public class LibraryService
    {
        private readonly IRepository<LibraryItem> _itemRepo = new Repository<LibraryItem>();
        private readonly IRepository<Reader> _readerRepo = new Repository<Reader>();
        private readonly IRepository<Loan> _loanRepo = new Repository<Loan>();

        // Події (publisher): сервіс лише повідомляє про зміни, а хто на них реагує — йому невідомо
        public event EventHandler<ItemAddedEventArgs> ItemAdded;
        public event EventHandler<ItemBorrowedEventArgs> ItemBorrowed;
        public event EventHandler<ReaderAddedEventArgs> ReaderAdded;
        public event EventHandler<RuleViolatedEventArgs> RuleViolated;

        // Делегат для помилок підписників (за потреби задається ззовні)
        public Action<Exception> SubscriberErrorHandler { get; set; }

        public void AddItem(LibraryItem item)
        {
            LockedRun(() => _itemRepo.Add(item));
            RaiseEvent(ItemAdded, new ItemAddedEventArgs(item));
        }

        // Генерує подію про порушення правила і повертає виняток, який потім кидається
        private DomainException ReportViolation(string operation, DomainException exception)
        {
            RaiseEvent(RuleViolated, new RuleViolatedEventArgs(operation, exception));
            return exception;
        }

        // Викликає підписників по одному: помилка одного не блокує решту і не ламає основну операцію
        private void RaiseEvent<T>(EventHandler<T> handler, T args) where T : EventArgs
        {
            if (handler == null)
                return;

            foreach (EventHandler<T> subscriber in handler.GetInvocationList())
            {
                try
                {
                    subscriber(this, args);
                }
                catch (Exception ex)
                {
                    SubscriberErrorHandler?.Invoke(ex);
                }
            }
        }

        public void AddReader(Reader reader)
        {
            LockedRun(() => _readerRepo.Add(reader));
            RaiseEvent(ReaderAdded, new ReaderAddedEventArgs(reader));
        }

        // Доступ до даних для модуля звітності та аналітики
        public List<LibraryItem> GetAllItems() => LockedGet(() => _itemRepo.GetAll().ToList());
        public List<Reader> GetAllReaders() => LockedGet(() => _readerRepo.GetAll().ToList());
        public List<Loan> GetAllLoans() => LockedGet(() => _loanRepo.GetAll().ToList());

        public List<LibraryItem> GetAllAvailableItems()
        {
            return _itemRepo.GetAll().Where(i => i.IsAvailable).ToList();
        }

        // Делегати (ПР №4): поведінка передається параметром
        // Predicate — критерій пошуку (фільтрації)
        public List<LibraryItem> FindItems(Predicate<LibraryItem> predicate)
        {
            return _itemRepo.Find(predicate).ToList();
        }

        // Func — користувацький ключ сортування
        public List<LibraryItem> GetSortedItems<TKey>(Func<LibraryItem, TKey> keySelector)
        {
            return _itemRepo.GetAll().OrderBy(keySelector).ToList();
        }

        // Action — довільна дія над кожним матеріалом
        public void ForEachItem(Action<LibraryItem> action)
        {
            foreach (var item in _itemRepo.GetAll())
            {
                action(item);
            }
        }

        // Синхронізація (ЛР №7). За замовчуванням вимкнена, щоб можна було відтворити race condition.
        public bool UseLocking { get; set; }

        // Точка розширення для тестування конкурентності: викликається між перевіркою доступності і зміною стану
        public Action BeforeCommitHook { get; set; }

        private readonly object _sync = new object();

        // Допоміжні методи (ПР №7): виконують дію під lock, якщо синхронізацію увімкнено
        private void LockedRun(Action action)
        {
            if (!UseLocking)
            {
                action();
                return;
            }

            lock (_sync)
            {
                action();
            }
        }

        private T LockedGet<T>(Func<T> func)
        {
            if (!UseLocking)
                return func();

            lock (_sync)
            {
                return func();
            }
        }

        // Підхід 1: виняток як помилка виконання (кидає DomainException)
        public Loan BorrowItem(int readerId, int itemId)
        {
            if (!UseLocking)
                return BorrowItemCore(readerId, itemId);

            // Перевірка доступності і зміна стану — єдина критична секція.
            // Події генеруються всередині lock, тому підписники не повинні викликати сервіс назад із інших потоків (ризик взаємоблокування).
            lock (_sync)
            {
                return BorrowItemCore(readerId, itemId);
            }
        }

        private Loan BorrowItemCore(int readerId, int itemId)
        {
            var reader = _readerRepo.GetById(readerId);
            var item = _itemRepo.GetById(itemId);

            if (reader == null)
                throw ReportViolation("Видача матеріалу", new EntityNotFoundException("Читача", readerId));
            if (item == null)
                throw ReportViolation("Видача матеріалу", new EntityNotFoundException("Матеріал", itemId));

            if (!item.IsAvailable)
                throw ReportViolation("Видача матеріалу", new ItemNotAvailableException(itemId));

            BeforeCommitHook?.Invoke();

            item.IsAvailable = false;
            var loan = new Loan
            {
                ItemId = item.Id,
                ReaderId = reader.Id,
                IssueDate = DateTime.Now
            };
            _loanRepo.Add(loan);
            RaiseEvent(ItemBorrowed, new ItemBorrowedEventArgs(item, reader, loan));
            return loan;
        }

        // Підхід 2: Result<T> — очікувана помилка повертається як результат, а не кидається
        public Result<Loan> TryBorrowItem(int readerId, int itemId)
        {
            try
            {
                return Result<Loan>.Success(BorrowItem(readerId, itemId));
            }
            catch (DomainException ex)
            {
                return Result<Loan>.Failure(ex.Message);
            }
        }

        // Безпечне створення і додавання книги з користувацьких даних
        public Result<Book> TryAddBook(string title, string author, int pages)
        {
            try
            {
                var book = new Book(title, author, pages);
                AddItem(book);
                return Result<Book>.Success(book);
            }
            catch (ValidationException ex)
            {
                return Result<Book>.Failure(ex.Message);
            }
        }
    }


    // 5. МОДУЛЬ ЗВІТНОСТІ ТА ЕКСПОРТУ ДАНИХ (ЛР №2)

    public class ReportException : Exception
    {
        public ReportException(string message, Exception inner) : base(message, inner) { }
    }

    public class ReportService
    {
        private const string Header = "Id;Тип;Назва;Деталі;Статус;Читач;Дата видачі";
        private readonly LibraryService _service;

        public ReportService(LibraryService service)
        {
            _service = service;
        }

        // Підсумкова статистика
        public string GetSummary()
        {
            var items = _service.GetAllItems();
            int total = items.Count;
            int available = items.Count(i => i.IsAvailable);
            return $"Всього матеріалів: {total}, доступно: {available}, видано: {total - available}";
        }

        // Будує рядки CSV: заголовок і по одному рядку на матеріал.
        // Спільна логіка для синхронного та асинхронного експорту, тому обидва дають однаковий файл.
        private List<string> BuildCsvLines()
        {
            var items = _service.GetAllItems();
            var readers = _service.GetAllReaders();
            var loans = _service.GetAllLoans();
            var lines = new List<string> { Header };

            foreach (var item in items)
            {
                string type = "Інше";
                string details = "";

                if (item is Book book)
                {
                    type = "Книга";
                    details = $"Автор: {book.Author}, сторінок: {book.Pages}";
                }
                else if (item is Magazine magazine)
                {
                    type = "Журнал";
                    details = $"Випуск №{magazine.IssueNumber}";
                }

                var loan = loans.FirstOrDefault(l => l.ItemId == item.Id);
                var reader = loan == null ? null : readers.FirstOrDefault(r => r.Id == loan.ReaderId);

                string status = item.IsAvailable ? "Доступний" : "Виданий";
                string readerName = reader != null ? reader.Name : "";
                string issueDate = loan != null ? loan.IssueDate.ToString("yyyy-MM-dd HH:mm") : "";

                lines.Add(string.Join(";",
                    item.Id, type, Escape(item.Title), Escape(details), status, Escape(readerName), issueDate));
            }

            return lines;
        }

        // Формує звіт і зберігає його у CSV-файл. Повертає кількість записаних рядків.
        public int ExportToCsv(string path)
        {
            var lines = BuildCsvLines();

            try
            {
                // UTF-8 з BOM, щоб Excel коректно відображав українські літери
                File.WriteAllLines(path, lines, new UTF8Encoding(true));
                return lines.Count - 1;
            }
            catch (Exception ex) when (IsIoError(ex))
            {
                throw ConvertException(ex);
            }
        }

        // Асинхронний експорт (ЛР №9). Спочатку пишеться тимчасовий файл, і лише після успішного запису він
        // замінює справжній звіт: при скасуванні чи помилці попередній звіт залишається цілим.
        // delayPerRowMs імітує повільний диск (для демонстрації скасування).
        public async Task<int> ExportToCsvAsync(string path, int delayPerRowMs, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            var lines = BuildCsvLines();
            string tempPath = path + ".tmp";
            bool completed = false;

            try
            {
                if (string.IsNullOrWhiteSpace(path))
                    throw new ArgumentException("Порожній шлях до файлу.");

                using (var writer = new StreamWriter(tempPath, false, new UTF8Encoding(true)))
                {
                    foreach (var line in lines)
                    {
                        token.ThrowIfCancellationRequested();
                        await writer.WriteLineAsync(line);

                        if (delayPerRowMs > 0)
                            await Task.Delay(delayPerRowMs, token);
                    }

                    await writer.FlushAsync();
                }

                if (File.Exists(path))
                    File.Delete(path);
                File.Move(tempPath, path);

                completed = true;
                return lines.Count - 1;
            }
            catch (Exception ex) when (IsIoError(ex))
            {
                throw ConvertException(ex);
            }
            finally
            {
                if (!completed)
                    TryDeleteFile(tempPath);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception)
            {
                // Прибирання тимчасового файлу — спроба «за можливістю», вона не повинна ховати первинну помилку
            }
        }

        // Зчитує збережений звіт
        public string[] ReadReport(string path)
        {
            try
            {
                return File.ReadAllLines(path, Encoding.UTF8);
            }
            catch (Exception ex) when (IsIoError(ex))
            {
                throw ConvertException(ex);
            }
        }

        // Зберігає готові рядки (наприклад, аналітичний звіт) у текстовий файл
        public void SaveLines(string path, IEnumerable<string> lines)
        {
            try
            {
                File.WriteAllLines(path, lines, new UTF8Encoding(true));
            }
            catch (Exception ex) when (IsIoError(ex))
            {
                throw ConvertException(ex);
            }
        }

        // Асинхронне читання збереженого звіту (ЛР №9)
        public async Task<string[]> ReadReportAsync(string path, CancellationToken token)
        {
            try
            {
                var lines = new List<string>();

                using (var reader = new StreamReader(path, Encoding.UTF8))
                {
                    string line;
                    while ((line = await reader.ReadLineAsync()) != null)
                    {
                        token.ThrowIfCancellationRequested();
                        lines.Add(line);
                    }
                }

                return lines.ToArray();
            }
            catch (Exception ex) when (IsIoError(ex))
            {
                throw ConvertException(ex);
            }
        }

        // Перевіряє коректність файлу: заголовок і кількість записів
        public bool Verify(string path, out string message)
        {
            string[] lines = ReadReport(path);
            return CheckLines(lines, out message);
        }

        // Асинхронна перевірка: out-параметри в async-методах неможливі, тому результат повертається як Result<string>
        public async Task<Result<string>> VerifyAsync(string path, CancellationToken token)
        {
            string[] lines = await ReadReportAsync(path, token);

            string message;
            bool isValid = CheckLines(lines, out message);

            return isValid ? Result<string>.Success(message) : Result<string>.Failure(message);
        }

        // Спільна логіка перевірки для синхронного й асинхронного варіантів
        private bool CheckLines(string[] lines, out string message)
        {
            if (lines.Length == 0 || lines[0] != Header)
            {
                message = "Файл пошкоджений: некоректний заголовок.";
                return false;
            }

            int expected = _service.GetAllItems().Count;
            int actual = lines.Length - 1;

            if (actual != expected)
            {
                message = $"Кількість записів не збігається: у файлі {actual}, у системі {expected}.";
                return false;
            }

            message = $"Файл коректний. Записів: {actual}.";
            return true;
        }

        // Екранування значень для CSV
        private static string Escape(string value)
        {
            if (value.Contains(";") || value.Contains("\""))
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            return value;
        }

        private static bool IsIoError(Exception ex)
        {
            return ex is IOException
                || ex is UnauthorizedAccessException
                || ex is ArgumentException
                || ex is NotSupportedException;
        }

        private static ReportException ConvertException(Exception ex)
        {
            if (ex is UnauthorizedAccessException)
                return new ReportException("Немає доступу до файлу або директорії.", ex);
            if (ex is DirectoryNotFoundException)
                return new ReportException("Директорію не знайдено.", ex);
            if (ex is FileNotFoundException)
                return new ReportException("Файл не знайдено.", ex);
            if (ex is PathTooLongException)
                return new ReportException("Шлях до файлу занадто довгий.", ex);
            if (ex is ArgumentException || ex is NotSupportedException)
                return new ReportException("Некоректний шлях до файлу.", ex);

            return new ReportException("Помилка вводу/виводу (файл може бути зайнятий іншою програмою).", ex);
        }
    }

    // 5.1 ІНТЕРФЕЙСИ-КОНТРАКТИ (ПР №5)
    // Компоненти залежать від контрактів (ILogger, INotifier, IRepository<T>), а не від конкретних класів,
    // тому реалізацію можна замінити без зміни коду, який її використовує.

    // Контракт журналювання
    public interface ILogger
    {
        void Info(string message);
        void Warning(string message);
        void Error(string operation, Exception ex);
    }

    // Контракт сповіщення користувача
    public interface INotifier
    {
        void Notify(string message);
    }

    // Реалізація 1: сповіщення в консоль
    public class ConsoleNotifier : INotifier
    {
        private readonly string _prefix;

        public ConsoleNotifier(string prefix = "")
        {
            _prefix = prefix;
        }

        public void Notify(string message)
        {
            Console.WriteLine(_prefix + message);
        }
    }

    // Реалізація 2: сповіщення накопичуються в пам'яті (зручно для перевірки без консолі)
    public class MemoryNotifier : INotifier
    {
        private readonly List<string> _messages = new List<string>();

        public IReadOnlyList<string> Messages => _messages;

        public void Notify(string message)
        {
            _messages.Add(message);
        }
    }

    // Альтернативна реалізація ILogger: вивід у консоль замість файлу
    public class ConsoleLogger : ILogger
    {
        public void Info(string message)
        {
            Console.WriteLine($"  [LOG INFO] {message}");
        }

        public void Warning(string message)
        {
            Console.WriteLine($"  [LOG WARNING] {message}");
        }

        public void Error(string operation, Exception ex)
        {
            Console.WriteLine($"  [LOG ERROR] {operation} | {ex.GetType().Name}: {ex.Message}");
        }
    }


    // 6. ЛОГУВАННЯ ТА ЦЕНТРАЛІЗОВАНА ОБРОБКА ПОМИЛОК (ЛР №3)

    // Журнал подій: запис у текстовий лог-файл (часова позначка, рівень, тип помилки, повідомлення, текст винятку)
    public class Logger : ILogger
    {
        private readonly string _path;
        private readonly object _sync = new object();

        public string FilePath => _path;

        public Logger(string path)
        {
            _path = path;
        }

        public void Info(string message) => Write("INFO", message);

        public void Warning(string message) => Write("WARNING", message);

        // Записує виняток: порушення бізнес-правил — WARNING, технічні й неочікувані збої — ERROR
        public void Error(string operation, Exception ex)
        {
            string level = ex is DomainException ? "WARNING" : "ERROR";
            string details = ex.ToString().Replace(Environment.NewLine, Environment.NewLine + "    ");

            Write(level,
                $"Операція: {operation} | Тип: {ex.GetType().Name} | Повідомлення: {ex.Message}"
                + Environment.NewLine + "    Виняток: " + details);
        }

        // Повертає останні записи журналу (лише перші рядки записів, без стеку викликів)
        public List<string> ReadLast(int count)
        {
            try
            {
                if (!File.Exists(_path))
                    return new List<string>();

                var records = File.ReadAllLines(_path, Encoding.UTF8)
                    .Where(l => l.Length > 0 && char.IsDigit(l[0]))
                    .ToList();

                return records.Skip(Math.Max(0, records.Count - count)).ToList();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"УВАГА: не вдалося прочитати журнал: {ex.Message}");
                return new List<string>();
            }
        }

        // Сам логер ніколи не «валить» програму: якщо запис неможливий — лише попередження в консолі
        private void Write(string level, string message)
        {
            string record = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}";

            try
            {
                lock (_sync)
                {
                    string directory = Path.GetDirectoryName(Path.GetFullPath(_path));
                    if (!string.IsNullOrEmpty(directory))
                        Directory.CreateDirectory(directory);

                    File.AppendAllText(_path, record + Environment.NewLine, new UTF8Encoding(true));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"УВАГА: не вдалося записати у журнал: {ex.Message}");
            }
        }
    }

    // Централізований обробник помилок: єдина точка безпечного запуску критичних операцій
    public class SafeExecutor
    {
        private readonly ILogger _logger;

        public SafeExecutor(ILogger logger)
        {
            _logger = logger;
        }

        // Виконує операцію, перехоплює будь-який виняток, пише його в журнал і повідомляє користувача.
        // Повертає true, якщо операція виконана без помилок.
        public bool Execute(string operation, Action action)
        {
            _logger.Info($"Початок операції: {operation}");

            try
            {
                action();
                _logger.Info($"Операцію виконано успішно: {operation}");
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error(operation, ex);
                Console.WriteLine(GetUserMessage(ex));
                return false;
            }
        }

        // Асинхронна версія Execute (ПР №8): await не блокує потік, а винятки з Task потрапляють у той самий catch.
        // Скасування — очікувана ситуація, тому воно фіксується як WARNING, а не як ERROR.
        public async Task<bool> ExecuteAsync(string operation, Func<Task> action)
        {
            _logger.Info($"Початок операції: {operation}");

            try
            {
                await action();
                _logger.Info($"Операцію виконано успішно: {operation}");
                return true;
            }
            catch (OperationCanceledException)
            {
                _logger.Warning($"Операцію скасовано: {operation}");
                Console.WriteLine("  ОПЕРАЦІЮ СКАСОВАНО: " + operation);
                return false;
            }
            catch (Exception ex)
            {
                _logger.Error(operation, ex);
                Console.WriteLine(GetUserMessage(ex));
                return false;
            }
        }

        private static string GetUserMessage(Exception ex)
        {
            if (ex is FormatException)
                return "ПОМИЛКА: Введіть коректне число!";
            if (ex is ReportException)
                return $"ПОМИЛКА ФАЙЛУ: {ex.Message}";
            if (ex is DomainException)
                return $"ПОМИЛКА ПРЕДМЕТНОЇ ОБЛАСТІ ({ex.GetType().Name}): {ex.Message}";

            return $"НЕОЧІКУВАНА ПОМИЛКА: {ex.Message}";
        }
    }

    // 7. ПІДПИСНИКИ ПОДІЙ (ЛР №4)
    // Підписники незалежні один від одного і реагують на ті самі події по-різному.
    // Вони знають про LibraryService, але LibraryService про них — ні (слабка зв'язаність).

    // Підписник 1: формує повідомлення для користувача
    public class NotificationSubscriber
    {
        private readonly LibraryService _service;
        private readonly INotifier _notifier;

        public NotificationSubscriber(LibraryService service, INotifier notifier)
        {
            _service = service;
            _notifier = notifier;

            _service.ItemAdded += OnItemAdded;
            _service.ReaderAdded += OnReaderAdded;
            _service.ItemBorrowed += OnItemBorrowed;
            _service.RuleViolated += OnRuleViolated;
        }

        // Відписка від усіх подій
        public void Detach()
        {
            _service.ItemAdded -= OnItemAdded;
            _service.ReaderAdded -= OnReaderAdded;
            _service.ItemBorrowed -= OnItemBorrowed;
            _service.RuleViolated -= OnRuleViolated;
        }

        private void OnItemAdded(object sender, ItemAddedEventArgs e)
        {
            _notifier.Notify($"[Повідомлення] До фонду додано: '{e.Item.Title}' (ID {e.Item.Id}).");
        }

        private void OnReaderAdded(object sender, ReaderAddedEventArgs e)
        {
            _notifier.Notify($"[Повідомлення] Зареєстровано читача: {e.Reader.Name} (ID {e.Reader.Id}).");
        }

        private void OnItemBorrowed(object sender, ItemBorrowedEventArgs e)
        {
            _notifier.Notify($"[Повідомлення] Читачу {e.Reader.Name} видано '{e.Item.Title}'.");
        }

        private void OnRuleViolated(object sender, RuleViolatedEventArgs e)
        {
            _notifier.Notify($"[Увага] Операцію \"{e.Operation}\" відхилено: {e.Exception.Message}");
        }
    }

    // Підписник 2: журнал подій предметної області (окремий файл)
    public class JournalSubscriber
    {
        private readonly ILogger _journal;

        public JournalSubscriber(ILogger journal, LibraryService service)
        {
            _journal = journal;

            service.ItemAdded += OnItemAdded;
            service.ReaderAdded += OnReaderAdded;
            service.ItemBorrowed += OnItemBorrowed;
            service.RuleViolated += OnRuleViolated;
        }

        private void OnItemAdded(object sender, ItemAddedEventArgs e)
        {
            _journal.Info($"ItemAdded | матеріал ID {e.Item.Id} '{e.Item.Title}'");
        }

        private void OnReaderAdded(object sender, ReaderAddedEventArgs e)
        {
            _journal.Info($"ReaderAdded | читач ID {e.Reader.Id} '{e.Reader.Name}'");
        }

        private void OnItemBorrowed(object sender, ItemBorrowedEventArgs e)
        {
            _journal.Info($"ItemBorrowed | матеріал ID {e.Item.Id} видано читачу '{e.Reader.Name}' (ID {e.Reader.Id})");
        }

        private void OnRuleViolated(object sender, RuleViolatedEventArgs e)
        {
            _journal.Warning($"RuleViolated | {e.Operation}: {e.Exception.GetType().Name} — {e.Exception.Message}");
        }
    }

    // Підписник 3: статистичний підрахунок
    public class StatisticsSubscriber
    {
        public int AddedCount { get; private set; }
        public int ReadersCount { get; private set; }
        public int BorrowedCount { get; private set; }
        public int ViolationsCount { get; private set; }

        public StatisticsSubscriber(LibraryService service)
        {
            service.ItemAdded += (sender, e) => AddedCount++;
            service.ReaderAdded += (sender, e) => ReadersCount++;
            service.ItemBorrowed += (sender, e) => BorrowedCount++;
            service.RuleViolated += (sender, e) => ViolationsCount++;
        }

        public string GetSummary()
        {
            return $"Додано матеріалів: {AddedCount}, читачів: {ReadersCount}, " +
                   $"видано: {BorrowedCount}, відхилено операцій: {ViolationsCount}";
        }
    }


    // 8. АНАЛІТИЧНІ LINQ-ЗАПИТИ (ПР №6)
    // Окремий клас-«споживач» даних: бере їх із LibraryService і будує запити, нічого не змінюючи у сервісі.

    // Рядок звіту про видачі (результат проєкції з'єднання трьох колекцій)
    public class LoanReportRow
    {
        public string ItemTitle { get; set; }
        public string ReaderName { get; set; }
        public DateTime IssueDate { get; set; }
    }

    // Підсумкова статистика групи матеріалів за типом
    public class TypeStatistics
    {
        public string TypeName { get; set; }
        public int Total { get; set; }
        public int Available { get; set; }
        public int Borrowed { get; set; }
        public double? AveragePages { get; set; }   // null, якщо у групі немає книг
    }

    // Активність читача: скільки видач і коли остання
    public class ReaderActivity
    {
        public string ReaderName { get; set; }
        public int LoansCount { get; set; }
        public DateTime LastIssue { get; set; }
    }

    // Агрегати за кількістю сторінок
    public class PagesStatistics
    {
        public int BooksCount { get; set; }
        public int TotalPages { get; set; }
        public double AveragePages { get; set; }
        public int MinPages { get; set; }
        public int MaxPages { get; set; }
    }

    public class LibraryAnalytics
    {
        private readonly LibraryService _service;

        public LibraryAnalytics(LibraryService service)
        {
            _service = service;
        }

        public static string GetTypeName(LibraryItem item)
        {
            if (item is Book) return "Книга";
            if (item is Magazine) return "Журнал";
            return "Інше";
        }

        // Запит 1. ФІЛЬТРАЦІЯ (Where + OfType): книги, у яких більше за minPages сторінок.
        // Повертає IEnumerable — запит відкладений і виконається під час перебору.
        public IEnumerable<Book> GetBooksLongerThan(int minPages)
        {
            return _service.GetAllItems()
                .OfType<Book>()
                .Where(b => b.Pages > minPages);
        }

        // Запит 2. СОРТУВАННЯ (OrderByDescending + ThenBy): книги від найбільших до найменших,
        // при однаковій кількості сторінок — за назвою.
        public List<Book> GetBooksByPagesDescending()
        {
            return _service.GetAllItems()
                .OfType<Book>()
                .OrderByDescending(b => b.Pages)
                .ThenBy(b => b.Title)
                .ToList();
        }

        // Запит 3. ПРОЄКЦІЯ (Select): з об'єктів доменної моделі отримуємо лише потрібні рядки.
        public List<string> GetItemCards()
        {
            return _service.GetAllItems()
                .Select(i => $"{GetTypeName(i)}: '{i.Title}' — {(i.IsAvailable ? "доступний" : "виданий")}")
                .ToList();
        }

        // Запит 4. АГРЕГУВАННЯ (Count, Sum, Average, Min, Max): підсумки за сторінками книг.
        // Перевірка Any() потрібна, бо Average/Min/Max на порожній послідовності кидають InvalidOperationException.
        public PagesStatistics GetPagesStatistics()
        {
            var pages = _service.GetAllItems()
                .OfType<Book>()
                .Select(b => b.Pages)
                .ToList();

            if (!pages.Any())
                return new PagesStatistics();

            return new PagesStatistics
            {
                BooksCount = pages.Count,
                TotalPages = pages.Sum(),
                AveragePages = pages.Average(),
                MinPages = pages.Min(),
                MaxPages = pages.Max()
            };
        }

        // Запит 5. З'ЄДНАННЯ (join) трьох колекцій у query syntax: видача -> матеріал -> читач.
        public List<LoanReportRow> GetLoanReport()
        {
            var items = _service.GetAllItems();
            var readers = _service.GetAllReaders();
            var loans = _service.GetAllLoans();

            var query = from l in loans
                        join i in items on l.ItemId equals i.Id
                        join r in readers on l.ReaderId equals r.Id
                        orderby l.IssueDate
                        select new LoanReportRow
                        {
                            ItemTitle = i.Title,
                            ReaderName = r.Name,
                            IssueDate = l.IssueDate
                        };

            return query.ToList();
        }

        // Запит 6. ГРУПУВАННЯ (GroupBy) + підсумкова статистика по кожній групі.
        public List<TypeStatistics> GetStatisticsByType()
        {
            return _service.GetAllItems()
                .GroupBy(i => GetTypeName(i))
                .Select(g => new TypeStatistics
                {
                    TypeName = g.Key,
                    Total = g.Count(),
                    Available = g.Count(i => i.IsAvailable),
                    Borrowed = g.Count(i => !i.IsAvailable),
                    AveragePages = g.OfType<Book>().Any()
                        ? g.OfType<Book>().Average(b => (double)b.Pages)
                        : (double?)null
                })
                .OrderByDescending(s => s.Total)
                .ToList();
        }

        // Запит 7. ГРУПУВАННЯ видач за читачем (query syntax: group ... into + join):
        // найактивніші читачі першими.
        public List<ReaderActivity> GetReaderActivity()
        {
            var loans = _service.GetAllLoans();
            var readers = _service.GetAllReaders();

            var query = from l in loans
                        group l by l.ReaderId into g
                        join r in readers on g.Key equals r.Id
                        orderby g.Count() descending, r.Name
                        select new ReaderActivity
                        {
                            ReaderName = r.Name,
                            LoansCount = g.Count(),
                            LastIssue = g.Max(x => x.IssueDate)
                        };

            return query.ToList();
        }

        // Запит 8 (ЛР №6). ГРУПУВАННЯ книг за автором: кількість, сума і середнє сторінок.
        public List<AuthorStatistics> GetBooksByAuthor()
        {
            return _service.GetAllItems()
                .OfType<Book>()
                .GroupBy(b => b.Author)
                .Select(g => new AuthorStatistics
                {
                    Author = g.Key,
                    BooksCount = g.Count(),
                    TotalPages = g.Sum(b => b.Pages),
                    AveragePages = g.Average(b => (double)b.Pages)
                })
                .OrderByDescending(a => a.BooksCount)
                .ThenBy(a => a.Author)
                .ToList();
        }

        // Категорія обсягу книги за кількістю сторінок
        public static string GetSizeCategory(Book book)
        {
            if (book.Pages < 200) return "1. Тонкі (до 200 стор.)";
            if (book.Pages <= 500) return "2. Середні (200–500 стор.)";
            return "3. Великі (понад 500 стор.)";
        }

        // Запит 9 (ЛР №6). ГРУПУВАННЯ книг за категорією обсягу: кількість, середнє і максимум.
        public List<SizeStatistics> GetBooksBySize()
        {
            return _service.GetAllItems()
                .OfType<Book>()
                .GroupBy(b => GetSizeCategory(b))
                .OrderBy(g => g.Key)
                .Select(g => new SizeStatistics
                {
                    Category = g.Key.Substring(3),
                    Count = g.Count(),
                    AveragePages = g.Average(b => (double)b.Pages),
                    MaxPages = g.Max(b => b.Pages)
                })
                .ToList();
        }

        // Найбільша і найменша книга (Max/Min по властивості через OrderBy + First/Last)
        public Book GetLongestBook()
        {
            return _service.GetAllItems().OfType<Book>().OrderByDescending(b => b.Pages).FirstOrDefault();
        }

        public Book GetShortestBook()
        {
            return _service.GetAllItems().OfType<Book>().OrderBy(b => b.Pages).FirstOrDefault();
        }
    }

    // 9. АНАЛІТИЧНИЙ ЗВІТ (ЛР №6)

    public class AuthorStatistics
    {
        public string Author { get; set; }
        public int BooksCount { get; set; }
        public int TotalPages { get; set; }
        public double AveragePages { get; set; }
    }

    public class SizeStatistics
    {
        public string Category { get; set; }
        public int Count { get; set; }
        public double AveragePages { get; set; }
        public int MaxPages { get; set; }
    }

    // Збирає комплексний звіт із результатів LINQ-запитів. Повертає рядки, які можна вивести в консоль або зберегти у файл.
    public class AnalyticalReportBuilder
    {
        private readonly LibraryAnalytics _analytics;

        public AnalyticalReportBuilder(LibraryAnalytics analytics)
        {
            _analytics = analytics;
        }

        public List<string> Build()
        {
            var lines = new List<string>();
            var byType = _analytics.GetStatisticsByType();
            var pages = _analytics.GetPagesStatistics();
            var loans = _analytics.GetLoanReport();

            int total = byType.Sum(t => t.Total);
            int borrowed = byType.Sum(t => t.Borrowed);
            int available = byType.Sum(t => t.Available);

            lines.Add("==================================================");
            lines.Add("   АНАЛІТИЧНИЙ ЗВІТ БІБЛІОТЕКИ");
            lines.Add($"   Сформовано: {DateTime.Now:yyyy-MM-dd HH:mm}");
            lines.Add("==================================================");

            // Показник 1: загальні показники фонду (агрегати Sum, Average, Max, Min)
            lines.Add("");
            lines.Add("1. ЗАГАЛЬНІ ПОКАЗНИКИ");
            lines.Add($"   Матеріалів у фонді: {total} (доступно {available}, видано {borrowed})");
            lines.Add(total == 0
                ? "   Завантаженість фонду: немає даних"
                : $"   Завантаженість фонду: {borrowed * 100.0 / total:F1}%");
            lines.Add($"   Усього видач: {loans.Count}");

            if (pages.BooksCount == 0)
            {
                lines.Add("   Книг немає — показники за сторінками не обчислюються.");
            }
            else
            {
                lines.Add($"   Книг: {pages.BooksCount}, сторінок разом: {pages.TotalPages}, середнє: {pages.AveragePages:F1}");
                var longest = _analytics.GetLongestBook();
                var shortest = _analytics.GetShortestBook();
                lines.Add($"   Найбільша книга: '{longest.Title}' ({longest.Pages} стор.)");
                lines.Add($"   Найменша книга: '{shortest.Title}' ({shortest.Pages} стор.)");
            }

            // Показник 2: групування за типом матеріалу
            lines.Add("");
            lines.Add("2. ФОНД ЗА ТИПОМ МАТЕРІАЛУ");
            if (byType.Count == 0)
                lines.Add("   Немає даних.");
            foreach (var t in byType)
            {
                string avg = t.AveragePages.HasValue ? $", середнє сторінок: {t.AveragePages.Value:F1}" : "";
                lines.Add($"   {t.TypeName}: {t.Total} (доступно {t.Available}, видано {t.Borrowed}){avg}");
            }

            // Показник 3: групування книг за автором
            lines.Add("");
            lines.Add("3. КНИГИ ЗА АВТОРАМИ");
            var byAuthor = _analytics.GetBooksByAuthor();
            if (byAuthor.Count == 0)
                lines.Add("   Немає даних.");
            foreach (var a in byAuthor)
                lines.Add($"   {a.Author}: книг {a.BooksCount}, сторінок разом {a.TotalPages}, середнє {a.AveragePages:F1}");

            // Показник 4: групування книг за обсягом
            lines.Add("");
            lines.Add("4. КНИГИ ЗА ОБСЯГОМ");
            var bySize = _analytics.GetBooksBySize();
            if (bySize.Count == 0)
                lines.Add("   Немає даних.");
            foreach (var s in bySize)
                lines.Add($"   {s.Category}: {s.Count} шт., середнє {s.AveragePages:F1}, максимум {s.MaxPages} стор.");

            // Показник 5: активність читачів
            lines.Add("");
            lines.Add("5. АКТИВНІСТЬ ЧИТАЧІВ");
            var activity = _analytics.GetReaderActivity();
            if (activity.Count == 0)
                lines.Add("   Видач ще не було.");
            foreach (var r in activity)
                lines.Add($"   {r.ReaderName}: видач {r.LoansCount}, остання {r.LastIssue:yyyy-MM-dd HH:mm}");
            if (activity.Count > 0)
                lines.Add($"   Найактивніший читач: {activity.First().ReaderName}");

            lines.Add("");
            lines.Add("==================== КІНЕЦЬ ЗВІТУ ====================");
            return lines;
        }
    }

    // 10. КОНКУРЕНТНІСТЬ: RACE CONDITION ТА СИНХРОНІЗАЦІЯ (ЛР №7)

    // Спільний лічильник виданих матеріалів: три способи збільшення
    public class LoanCounter
    {
        private int _count;
        private readonly object _sync = new object();

        public int Count => Volatile.Read(ref _count);

        // Без синхронізації: _count++ — це читання, додавання і запис, які потоки можуть переплутати
        public void IncrementUnsafe()
        {
            _count++;
        }

        // Критична секція через lock
        public void IncrementLocked()
        {
            lock (_sync)
            {
                _count++;
            }
        }

        // Атомарна операція без блокування
        public void IncrementInterlocked()
        {
            Interlocked.Increment(ref _count);
        }
    }

    // Запускає потоки одночасно (після спільного сигналу) і збирає винятки
    public static class ThreadRunner
    {
        public static List<Exception> Run(int threadCount, Action<int> work)
        {
            var errors = new ConcurrentBag<Exception>();
            var start = new ManualResetEventSlim(false);
            var threads = new List<Thread>();

            for (int n = 0; n < threadCount; n++)
            {
                int index = n;
                var worker = new Thread(() =>
                {
                    start.Wait();
                    try
                    {
                        work(index);
                    }
                    catch (Exception ex)
                    {
                        errors.Add(ex);
                    }
                });
                threads.Add(worker);
                worker.Start();
            }

            start.Set();
            foreach (var thread in threads)
                thread.Join();

            return errors.ToList();
        }
    }

    // Демонстрація: спочатку без синхронізації (помилки), потім із синхронізацією (коректний результат)
    public static class RaceDemo
    {
        private const int CounterThreads = 8;
        private const int CounterOperations = 100000;
        private const int BorrowReaders = 16;
        private const int BorrowRounds = 5;

        public static List<string> BuildReport()
        {
            var lines = new List<string>();
            lines.Add("==================================================");
            lines.Add("   ЗВІТ ПРО ДЕМОНСТРАЦІЮ RACE CONDITION (ЛР №7)");
            lines.Add($"   Сформовано: {DateTime.Now:yyyy-MM-dd HH:mm}");
            lines.Add($"   Логічних процесорів: {Environment.ProcessorCount}");
            lines.Add("==================================================");

            // Сценарій 1: втрачені оновлення
            int expected = CounterThreads * CounterOperations;
            lines.Add("");
            lines.Add("1. ВТРАТА ОНОВЛЕНЬ: спільний лічильник виданих матеріалів");
            lines.Add($"   Потоків: {CounterThreads}, операцій на потік: {CounterOperations}, очікуваний результат: {expected}");
            lines.Add(RunCounter("Без синхронізації     ", c => c.IncrementUnsafe(), expected));
            lines.Add(RunCounter("З lock                ", c => c.IncrementLocked(), expected));
            lines.Add(RunCounter("З Interlocked.Increment", c => c.IncrementInterlocked(), expected));
            lines.Add("   (Без синхронізації результат непередбачуваний і щоразу різний; на деяких комп'ютерах втрати можуть бути невеликими.)");

            // Сценарій 2: подвійна видача однієї книги
            lines.Add("");
            lines.Add("2. НЕКОНСИСТЕНТНІ ДАНІ: одну книгу одночасно беруть кілька читачів");
            lines.Add($"   Читачів (потоків): {BorrowReaders}, раундів: {BorrowRounds}. Коректно: рівно 1 успішна видача і 1 запис видачі.");

            lines.Add("   --- Без синхронізації (UseLocking = false) ---");
            int badUnsafe = 0;
            for (int round = 1; round <= BorrowRounds; round++)
            {
                if (!RunBorrowRound(false, round, lines))
                    badUnsafe++;
            }

            lines.Add("   --- З синхронізацією (UseLocking = true, lock) ---");
            int badLocked = 0;
            for (int round = 1; round <= BorrowRounds; round++)
            {
                if (!RunBorrowRound(true, round, lines))
                    badLocked++;
            }

            lines.Add("");
            lines.Add("3. ВИСНОВКИ");
            lines.Add($"   Некоректних раундів без синхронізації: {badUnsafe} з {BorrowRounds}");
            lines.Add($"   Некоректних раундів із lock: {badLocked} з {BorrowRounds}");
            lines.Add("   Причина помилки: перевірка IsAvailable і встановлення IsAvailable = false — це дві окремі дії (check-then-act);");
            lines.Add("   між ними інші потоки встигають пройти ту саму перевірку, тому одну книгу видають кільком читачам.");
            lines.Add("   Рішення: lock робить перевірку і зміну стану єдиною критичною секцією — одночасно її виконує лише один потік.");
            lines.Add("==================== КІНЕЦЬ ЗВІТУ ====================");
            return lines;
        }

        private static string RunCounter(string title, Action<LoanCounter> increment, int expected)
        {
            var counter = new LoanCounter();
            var timer = Stopwatch.StartNew();

            ThreadRunner.Run(CounterThreads, index =>
            {
                for (int n = 0; n < CounterOperations; n++)
                    increment(counter);
            });

            timer.Stop();
            int actual = counter.Count;
            string verdict = actual == expected
                ? "КОРЕКТНО"
                : $"ПОМИЛКА: втрачено {expected - actual} оновлень";

            return $"   {title}: отримано {actual} — {verdict} ({timer.ElapsedMilliseconds} мс)";
        }

        // Один раунд: усі читачі одночасно беруть ту саму книгу. Повертає true, якщо результат коректний.
        private static bool RunBorrowRound(bool useLocking, int round, List<string> lines)
        {
            // Пауза між перевіркою і зміною стану збільшує вікно гонки, щоб помилка відтворювалась стабільно
            var service = new LibraryService
            {
                UseLocking = useLocking,
                BeforeCommitHook = () => Thread.Sleep(1)
            };

            var book = new Book("Кобзар", "Тарас Шевченко", 720);
            service.AddItem(book);

            var readers = new List<Reader>();
            for (int n = 0; n < BorrowReaders; n++)
            {
                var reader = new Reader { Name = "Читач " + (n + 1) };
                service.AddReader(reader);
                readers.Add(reader);
            }

            int success = 0;
            int rejected = 0;

            var errors = ThreadRunner.Run(BorrowReaders, index =>
            {
                try
                {
                    service.BorrowItem(readers[index].Id, book.Id);
                    Interlocked.Increment(ref success);
                }
                catch (ItemNotAvailableException)
                {
                    Interlocked.Increment(ref rejected);
                }
            });

            int loans = service.GetAllLoans().Count(l => l != null && l.ItemId == book.Id);
            bool ok = success == 1 && loans == 1 && errors.Count == 0 && !book.IsAvailable;

            lines.Add($"   Раунд {round}: успішних видач {success}, відхилено {rejected}, записів видачі {loans}, " +
                      $"технічних помилок {errors.Count} — {(ok ? "КОРЕКТНО" : "ПОМИЛКА")}");
            return ok;
        }
    }

    // 11. ПАРАЛЕЛЬНІ ОПЕРАЦІЇ ТА TPL (ПР №7)

    // Результат паралельного запуску: що очікували, що реально збереглося, які помилки виникли
    public class ParallelRunResult
    {
        public int Expected { get; set; }
        public int Stored { get; set; }
        public int Errors { get; set; }
        public List<string> Problems { get; set; } = new List<string>();

        public bool IsCorrect => Stored == Expected && Errors == 0 && Problems.Count == 0;
    }

    // Лічильник прогресу, безпечний для кількох потоків
    public class ImportProgress
    {
        private int _processed;

        public int Processed => Volatile.Read(ref _processed);

        public void Increment()
        {
            Interlocked.Increment(ref _processed);
        }
    }

    public static class ParallelOps
    {
        // Parallel.For: помилки окремих ітерацій не зупиняють решту, а лише рахуються
        public static int RunParallel(int count, int degree, Action<int> body)
        {
            int errors = 0;

            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = degree }, i =>
            {
                try
                {
                    body(i);
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref errors);
                }
            });

            return errors;
        }

        // Паралельне додавання матеріалів
        public static ParallelRunResult AddItemsParallel(bool useLocking, int count, int degree)
        {
            var service = new LibraryService { UseLocking = useLocking };

            int errors = RunParallel(count, degree, i =>
                service.AddItem(new Book("Книга " + i, "Автор", 100 + i % 500)));

            return new ParallelRunResult
            {
                Expected = count,
                Stored = service.GetAllItems().Count(item => item != null),
                Errors = errors,
                Problems = VerifyConsistency(service)
            };
        }

        // Паралельне створення зв'язків «читач — матеріал» (кожен читач бере свою книгу)
        public static ParallelRunResult CreateLinksParallel(bool useLocking, int count, int degree)
        {
            var service = new LibraryService { UseLocking = useLocking };
            var items = new List<LibraryItem>();
            var readers = new List<Reader>();

            for (int n = 0; n < count; n++)
            {
                var item = new Book("Книга " + n, "Автор", 100 + n % 500);
                var reader = new Reader { Name = "Читач " + n };
                service.AddItem(item);
                service.AddReader(reader);
                items.Add(item);
                readers.Add(reader);
            }

            int errors = RunParallel(count, degree, i =>
                service.BorrowItem(readers[i].Id, items[i].Id));

            return new ParallelRunResult
            {
                Expected = count,
                Stored = service.GetAllLoans().Count(l => l != null),
                Errors = errors,
                Problems = VerifyConsistency(service)
            };
        }

        // TPL: кілька задач Task<int> додають матеріали одночасно, результати збираються після завершення всіх
        public static int AddItemsInTasks(LibraryService service, int taskCount, int perTask)
        {
            var tasks = new List<Task<int>>();

            for (int t = 0; t < taskCount; t++)
            {
                int taskNumber = t;
                tasks.Add(Task.Run(() =>
                {
                    int added = 0;
                    for (int n = 0; n < perTask; n++)
                    {
                        service.AddItem(new Magazine($"Журнал {taskNumber}-{n}", n + 1));
                        added++;
                    }
                    return added;
                }));
            }

            Task.WaitAll(tasks.ToArray());
            return tasks.Sum(task => task.Result);
        }

        // Довга операція імпорту зі скасуванням.
        // throwOnCancel = true: скасування через ThrowIfCancellationRequested (задача завершується у стані Canceled).
        // throwOnCancel = false: кооперативне завершення без винятку (задача завершується у стані RanToCompletion).
        public static int ImportItems(LibraryService service, int count, int delayMs,
            CancellationToken token, ImportProgress progress, bool throwOnCancel)
        {
            for (int i = 0; i < count; i++)
            {
                if (throwOnCancel)
                    token.ThrowIfCancellationRequested();
                else if (token.IsCancellationRequested)
                    break;

                service.AddItem(new Book("Імпорт " + i, "Автор", 100 + i));
                progress.Increment();
                Thread.Sleep(delayMs);
            }

            return progress.Processed;
        }

        // Перевірка інваріантів: порожні записи, дублікати, зв'язок «видано» = «є запис видачі»
        public static List<string> VerifyConsistency(LibraryService service)
        {
            var problems = new List<string>();
            var items = service.GetAllItems();
            var loans = service.GetAllLoans();

            int nullItems = items.Count(i => i == null);
            if (nullItems > 0)
                problems.Add($"порожніх записів серед матеріалів: {nullItems}");

            int nullLoans = loans.Count(l => l == null);
            if (nullLoans > 0)
                problems.Add($"порожніх записів серед видач: {nullLoans}");

            var realItems = items.Where(i => i != null).ToList();
            var realLoans = loans.Where(l => l != null).ToList();

            int duplicateIds = realItems.GroupBy(i => i.Id).Count(g => g.Count() > 1);
            if (duplicateIds > 0)
                problems.Add($"повторюваних ID матеріалів: {duplicateIds}");

            int doubleLoans = realLoans.GroupBy(l => l.ItemId).Count(g => g.Count() > 1);
            if (doubleLoans > 0)
                problems.Add($"матеріалів, виданих більше одного разу: {doubleLoans}");

            int unavailable = realItems.Count(i => !i.IsAvailable);
            if (unavailable != realLoans.Count)
                problems.Add($"позначено виданими {unavailable}, а записів видачі {realLoans.Count}");

            return problems;
        }
    }

    // 12. ПАКЕТНА ПАРАЛЕЛЬНА ОБРОБКА НА TPL (ЛР №8)

    // Обробляє матеріали пакетами: кожен пакет — окрема задача Task.
    // Проміжні результати складаються в потокобезпечні черги, звідки їх читає головний потік.
    public class BatchProcessor
    {
        private readonly ConcurrentQueue<string> _cards = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> _messages = new ConcurrentQueue<string>();
        private readonly ConcurrentDictionary<int, int> _perBatch = new ConcurrentDictionary<int, int>();
        private int _processed;

        public int Processed => Volatile.Read(ref _processed);

        public List<string> GetCards() => _cards.ToList();

        public int GetBatchProcessed(int batchNumber)
        {
            int value;
            return _perBatch.TryGetValue(batchNumber, out value) ? value : 0;
        }

        public bool TryTakeMessage(out string message) => _messages.TryDequeue(out message);

        // Розбиває матеріали на пакети і запускає кожен пакет через Task.Run.
        // faultyBatch — індекс пакета (з нуля), у якому навмисно виникає збій; -1 — без збоїв.
        public List<Task> Start(IList<LibraryItem> items, int batchSize, int delayMs,
            CancellationToken token, int faultyBatch)
        {
            if (batchSize <= 0)
                throw new ValidationException("Розмір пакета", "Розмір пакета має бути більшим за 0.");

            var tasks = new List<Task>();
            int batchCount = (items.Count + batchSize - 1) / batchSize;

            for (int b = 0; b < batchCount; b++)
            {
                int batchNumber = b + 1;
                bool faulty = b == faultyBatch;
                var batch = items.Skip(b * batchSize).Take(batchSize).ToList();

                tasks.Add(Task.Run(() => ProcessBatch(batchNumber, batch, delayMs, token, faulty), token));
            }

            return tasks;
        }

        private void ProcessBatch(int batchNumber, List<LibraryItem> batch, int delayMs,
            CancellationToken token, bool faulty)
        {
            _messages.Enqueue($"[пакет {batchNumber}] старт, матеріалів: {batch.Count}");
            int done = 0;

            try
            {
                foreach (var item in batch)
                {
                    // Скасування кооперативне: токен перевіряється вручну, потік ніхто не «вбиває»
                    token.ThrowIfCancellationRequested();

                    if (faulty && done == batch.Count / 2)
                        throw new InvalidOperationException($"пакет {batchNumber}: пошкоджений запис '{item.Title}'");

                    // Імітація тривалої операції; очікування перривається одразу після скасування
                    if (token.WaitHandle.WaitOne(delayMs))
                        token.ThrowIfCancellationRequested();

                    _cards.Enqueue($"пакет {batchNumber}: {LibraryAnalytics.GetTypeName(item)} '{item.Title}' опрацьовано");
                    _perBatch.AddOrUpdate(batchNumber, 1, (key, value) => value + 1);
                    Interlocked.Increment(ref _processed);
                    done++;
                }

                _messages.Enqueue($"[пакет {batchNumber}] завершено, опрацьовано: {done}");
            }
            catch (OperationCanceledException)
            {
                _messages.Enqueue($"[пакет {batchNumber}] скасовано, опрацьовано: {done} з {batch.Count}");
                throw;
            }
            catch (Exception ex)
            {
                _messages.Enqueue($"[пакет {batchNumber}] ПОМИЛКА: {ex.Message}");
                throw;
            }
        }
    }

    // 13. АСИНХРОННІ ОПЕРАЦІЇ (ПР №8)
    // Усі методи повертають Task / Task<T>, приймають CancellationToken і не блокують потік під час очікування.
    // Помилка в async-методі не кидається синхронно: вона зберігається в Task і виникає в місці await.

    public class AsyncLibraryService
    {
        private readonly LibraryService _service;

        public AsyncLibraryService(LibraryService service)
        {
            _service = service;
        }

        // Асинхронний запис звіту у файл. Якщо запис скасовано або перервано помилкою, неповний файл видаляється.
        public async Task SaveReportAsync(string path, IEnumerable<string> lines, int delayPerLineMs, CancellationToken token)
        {
            if (lines == null)
                throw new ArgumentNullException(nameof(lines));

            bool completed = false;

            try
            {
                using (var writer = new StreamWriter(path, false, new UTF8Encoding(true)))
                {
                    foreach (var line in lines)
                    {
                        token.ThrowIfCancellationRequested();
                        await writer.WriteLineAsync(line);

                        // Імітація повільного диска або мережі: await не блокує потік
                        if (delayPerLineMs > 0)
                            await Task.Delay(delayPerLineMs, token);
                    }

                    await writer.FlushAsync();
                }

                completed = true;
            }
            catch (Exception ex) when (IsIoError(ex))
            {
                throw ToReportException(ex);
            }
            finally
            {
                if (!completed)
                    TryDelete(path);
            }
        }

        // Асинхронне читання збереженого звіту рядок за рядком
        public async Task<List<string>> ReadReportAsync(string path, CancellationToken token)
        {
            try
            {
                var result = new List<string>();

                using (var reader = new StreamReader(path, Encoding.UTF8))
                {
                    string line;
                    while ((line = await reader.ReadLineAsync()) != null)
                    {
                        token.ThrowIfCancellationRequested();
                        result.Add(line);
                    }
                }

                return result;
            }
            catch (Exception ex) when (IsIoError(ex))
            {
                throw ToReportException(ex);
            }
        }

        // Імітація зовнішнього запиту до каталогу партнерської бібліотеки
        public async Task<string> LookupExternalCatalogAsync(string title, int latencyMs, CancellationToken token)
        {
            Validator.EnsureNotEmpty(title, "Назва для пошуку");

            await Task.Delay(latencyMs, token);

            if (title.IndexOf("збій", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new TimeoutException($"Зовнішній каталог не відповів на запит '{title}'.");

            return $"Каталог партнера: '{title}' — знайдено, доступних примірників: {title.Length % 5 + 1}";
        }

        // Видача матеріалу після «погодження»: бізнес-винятки доходять до місця await без змін
        public async Task<Loan> BorrowItemAsync(int readerId, int itemId, int approvalMs, CancellationToken token)
        {
            await Task.Delay(approvalMs, token);
            return _service.BorrowItem(readerId, itemId);
        }

        private static bool IsIoError(Exception ex)
        {
            return ex is IOException
                || ex is UnauthorizedAccessException
                || ex is ArgumentException
                || ex is NotSupportedException;
        }

        private static ReportException ToReportException(Exception ex)
        {
            if (ex is UnauthorizedAccessException)
                return new ReportException("Немає доступу до файлу або директорії.", ex);
            if (ex is DirectoryNotFoundException)
                return new ReportException("Директорію не знайдено.", ex);
            if (ex is FileNotFoundException)
                return new ReportException("Файл не знайдено.", ex);
            if (ex is PathTooLongException)
                return new ReportException("Шлях до файлу занадто довгий.", ex);
            if (ex is ArgumentException || ex is NotSupportedException)
                return new ReportException("Некоректний шлях до файлу.", ex);

            return new ReportException("Помилка вводу/виводу (файл може бути зайнятий іншою програмою).", ex);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception)
            {
                // Видалення неповного файлу — спроба «за можливістю», вона не повинна ховати первинну помилку
            }
        }
    }

    // 14. ІНТЕГРАЦІЯ АСИНХРОННОСТІ У ПРОЄКТ (ЛР №9)

    // Ще одна реалізація ILogger: записи накопичуються в пам'яті (зручно для перевірок без файлів)
    public class MemoryLogger : ILogger
    {
        private readonly List<string> _entries = new List<string>();
        private readonly object _sync = new object();

        public IReadOnlyList<string> Entries
        {
            get
            {
                lock (_sync)
                {
                    return _entries.ToList();
                }
            }
        }

        public void Info(string message) => Add("INFO", message);

        public void Warning(string message) => Add("WARNING", message);

        public void Error(string operation, Exception ex)
        {
            Add(ex is DomainException ? "WARNING" : "ERROR", $"{operation} | {ex.GetType().Name}: {ex.Message}");
        }

        private void Add(string level, string message)
        {
            lock (_sync)
            {
                _entries.Add($"[{level}] {message}");
            }
        }
    }

    // Асинхронні сценарії над наявними модулями: бізнес-логіка, події, логування і звітність працюють без змін.
    public class AsyncLibraryWorkflow
    {
        private readonly LibraryService _service;
        private readonly ReportService _reports;
        private readonly ILogger _logger;

        public AsyncLibraryWorkflow(LibraryService service, ReportService reports, ILogger logger)
        {
            _service = service;
            _reports = reports;
            _logger = logger;
        }

        // Видача матеріалу з асинхронним автозбереженням звіту.
        // Помилка запису не скасовує видачу (як і в синхронному AutoSave), а скасування зупиняє лише збереження.
        public async Task<Loan> BorrowAndSaveAsync(int readerId, int itemId, string reportPath,
            int exportDelayMs, CancellationToken token)
        {
            // Якщо токен уже скасований, видача навіть не починається
            token.ThrowIfCancellationRequested();

            var loan = _service.BorrowItem(readerId, itemId);
            _logger.Info($"Видано матеріал ID {loan.ItemId} читачу ID {loan.ReaderId}.");

            try
            {
                await _reports.ExportToCsvAsync(reportPath, exportDelayMs, token);
                _logger.Info($"Звіт оновлено: {reportPath}");
            }
            catch (OperationCanceledException)
            {
                _logger.Warning("Автозбереження скасовано: видача залишається в системі, попередній файл звіту не змінено.");
                throw;
            }
            catch (ReportException ex)
            {
                _logger.Error("Автозбереження звіту", ex);
                Console.WriteLine($"  УВАГА: не вдалося зберегти дані у файл: {ex.Message}");
            }

            return loan;
        }

        // Видача без збереження звіту: виконується у пулі потоків, тому багато видач можна запускати одночасно
        public Task<Loan> BorrowAsync(int readerId, int itemId, CancellationToken token)
        {
            return Task.Run(() => _service.BorrowItem(readerId, itemId), token);
        }

        // Додавання книги після «перевірки у зовнішньому реєстрі»: валідація домену працює як і раніше
        public async Task<Book> AddBookAsync(string title, string author, int pages, int checkDelayMs, CancellationToken token)
        {
            await Task.Delay(checkDelayMs, token);

            var book = new Book(title, author, pages);
            _service.AddItem(book);
            _logger.Info($"Додано книгу ID {book.Id} '{book.Title}'.");
            return book;
        }
    }

    class Program
    {
        // Папка та файли, де зберігається інформація про те, хто що взяв, і журнал подій
        const string StorageFolder = @"C:\Users\Lenovo\Documents\C#";
        static readonly string StoragePath = Path.Combine(StorageFolder, "report.csv");
        static readonly string LogPath = Path.Combine(StorageFolder, "log.txt");
        static readonly string EventsJournalPath = Path.Combine(StorageFolder, "events.txt");
        static readonly string RaceReportPath = Path.Combine(StorageFolder, "race_report.txt");
        static readonly string AnalyticsReportPath = Path.Combine(StorageFolder, "analytics_report.txt");

        static readonly Logger Log = new Logger(LogPath);
        static readonly Logger EventsJournal = new Logger(EventsJournalPath);
        static readonly SafeExecutor Executor = new SafeExecutor(Log);

        static void Main()
        {
            LibraryService service = new LibraryService();
            ReportService reportService = new ReportService(service);
            LibraryAnalytics analytics = new LibraryAnalytics(service);


            service.AddItem(new Book("1984", "Джордж Орвелл", 328));
            service.AddItem(new Book("Кобзар", "Тарас Шевченко", 720));
            service.AddItem(new Magazine("Forbes Україна", 12));

            var reader = new Reader();
            reader.Name = "Іван Франко";
            service.AddReader(reader);
            Console.WriteLine($"Тестовий читач: {reader.Name} (ID: {reader.Id})");

            // Підписуємо незалежні компоненти на події сервісу
            service.SubscriberErrorHandler = ex => Log.Error("Підписник події", ex);
            var notifications = new NotificationSubscriber(service, new ConsoleNotifier());
            var journalSubscriber = new JournalSubscriber(EventsJournal, service);
            var statistics = new StatisticsSubscriber(service);

            // Створюємо папку для збереження даних, якщо її ще немає
            try
            {
                Directory.CreateDirectory(StorageFolder);
                Console.WriteLine($"Папка для даних: {StorageFolder}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"УВАГА: не вдалося створити папку {StorageFolder}: {ex.Message}");
            }

            Log.Info("Програму запущено.");
            Console.WriteLine($"Журнал подій: {LogPath}");

            while (true)
            {
                Console.WriteLine("\n=== МЕНЮ БІБЛІОТЕКИ (ЛР №9) ===");
                Console.WriteLine("1. Показати всі доступні матеріали");
                Console.WriteLine("2. Оформити видачу матеріалу читачу");
                Console.WriteLine("3. Зберегти звіт у файл (CSV)");
                Console.WriteLine("4. Прочитати та перевірити збережений звіт");
                Console.WriteLine("5. Демонстраційний сценарій");
                Console.WriteLine("6. Переглянути журнал подій");
                Console.WriteLine("7. Пошук матеріалів за назвою (Predicate)");
                Console.WriteLine("8. Сортування матеріалів (Func)");
                Console.WriteLine("9. Статистика подій (підписник)");
                Console.WriteLine("10. Переглянути журнал подій предметної області");
                Console.WriteLine("11. Демонстраційний сценарій ПР №5 (інтерфейси та колекція)");
                Console.WriteLine("12. Демонстраційний сценарій ЛР №5 (власна колекція)");
                Console.WriteLine("13. Аналітика LINQ (поточні дані бібліотеки)");
                Console.WriteLine("14. Демонстраційний сценарій ПР №6 (LINQ)");
                Console.WriteLine("15. Аналітичний звіт (ЛР №6, поточні дані)");
                Console.WriteLine("16. Демонстраційний сценарій ЛР №6 (аналітичний звіт)");
                Console.WriteLine("17. Демонстраційний сценарій ЛР №7 (race condition та lock)");
                Console.WriteLine("18. Демонстраційний сценарій ПР №7 (паралельність, TPL, CancellationToken)");
                Console.WriteLine("19. Демонстраційний сценарій ЛР №8 (пакетна обробка TPL і скасування)");
                Console.WriteLine("20. Демонстраційний сценарій ПР №8 (async/await)");
                Console.WriteLine("21. Демонстраційний сценарій ЛР №9 (інтеграція async у проєкт)");
                Console.WriteLine("0. Вийти");
                Console.Write("Ваш вибір: ");

                string choice = Console.ReadLine();

                // Усі критичні операції запускаються через єдину точку — Executor.Execute
                switch (choice)
                {
                    case "1":
                        Executor.Execute("Перегляд доступних матеріалів", () =>
                        {
                            var availableItems = service.GetAllAvailableItems();
                            Console.WriteLine("\n--- ДОСТУПНІ МАТЕРІАЛИ ---");
                            foreach (var item in availableItems)
                            {
                                Console.WriteLine(item.GetInfo());
                            }
                        });
                        break;

                    case "2":
                        Executor.Execute("Видача матеріалу", () =>
                        {
                            Console.Write("\nВведіть ID читача: ");
                            int readerId = int.Parse(Console.ReadLine());

                            Console.Write("Введіть ID матеріалу (книги/журналу): ");
                            int itemId = int.Parse(Console.ReadLine());

                            var loan = service.BorrowItem(readerId, itemId);
                            Log.Info($"Видано матеріал ID {loan.ItemId} читачу ID {loan.ReaderId}.");
                            AutoSave(reportService);
                        });
                        break;

                    case "3":
                        Executor.Execute("Збереження звіту у файл", () =>
                        {
                            Console.Write($"\nВведіть шлях до файлу (Enter = {StoragePath}): ");
                            string savePath = Console.ReadLine();
                            if (string.IsNullOrWhiteSpace(savePath))
                                savePath = StoragePath;

                            int saved = reportService.ExportToCsv(savePath);
                            Console.WriteLine($"Звіт збережено: {Path.GetFullPath(savePath)} (записів: {saved}).");
                            Console.WriteLine(reportService.GetSummary());
                            Log.Info($"Звіт збережено: {Path.GetFullPath(savePath)} (записів: {saved}).");
                        });
                        break;

                    case "4":
                        Executor.Execute("Читання та перевірка звіту", () =>
                        {
                            Console.Write($"\nВведіть шлях до файлу (Enter = {StoragePath}): ");
                            string readPath = Console.ReadLine();
                            if (string.IsNullOrWhiteSpace(readPath))
                                readPath = StoragePath;

                            Console.WriteLine("\n--- ВМІСТ ЗВІТУ ---");
                            foreach (var line in reportService.ReadReport(readPath))
                            {
                                Console.WriteLine(line);
                            }

                            string verifyMessage;
                            bool isValid = reportService.Verify(readPath, out verifyMessage);
                            Console.WriteLine(verifyMessage);
                            if (!isValid)
                                Log.Warning($"Перевірка звіту: {verifyMessage}");
                        });
                        break;

                    case "5":
                        RunDemo();
                        break;

                    case "6":
                        ShowLog(30);
                        break;

                    case "7":
                        Executor.Execute("Пошук матеріалів за назвою (Predicate)", () =>
                        {
                            Console.Write("\nВведіть частину назви: ");
                            string query = Console.ReadLine() ?? "";

                            // Критерій пошуку передається у вигляді лямбда-виразу
                            var found = service.FindItems(i => i.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                            PrintItems($"Знайдено за запитом \"{query}\"", found);
                        });
                        break;

                    case "8":
                        Executor.Execute("Сортування матеріалів (Func)", () =>
                        {
                            Console.WriteLine("\nСортувати: 1 - за назвою, 2 - за довжиною назви, 3 - за ID");
                            Console.Write("Ваш вибір: ");
                            string sortChoice = Console.ReadLine();

                            List<LibraryItem> sorted;
                            if (sortChoice == "1")
                                sorted = service.GetSortedItems(i => i.Title);
                            else if (sortChoice == "2")
                                sorted = service.GetSortedItems(i => i.Title.Length);
                            else if (sortChoice == "3")
                                sorted = service.GetSortedItems(i => i.Id);
                            else
                                throw new ValidationException("Варіант сортування", "Невідомий варіант сортування.");

                            PrintItems("Відсортований список", sorted);
                        });
                        break;

                    case "9":
                        Executor.Execute("Перегляд статистики подій", () =>
                        {
                            Console.WriteLine("\n--- СТАТИСТИКА ПОДІЙ ---");
                            Console.WriteLine(statistics.GetSummary());
                        });
                        break;

                    case "10":
                        ShowEventJournal(30);
                        break;

                    case "11":
                        RunInterfacesDemo();
                        break;

                    case "12":
                        RunCollectionDemo();
                        break;

                    case "13":
                        Executor.Execute("Аналітика LINQ", () => PrintAnalytics(analytics));
                        break;

                    case "14":
                        RunLinqDemo();
                        break;

                    case "15":
                        Executor.Execute("Аналітичний звіт", () => ShowAndSaveAnalyticalReport(analytics, reportService, AnalyticsReportPath));
                        break;

                    case "16":
                        RunAnalyticalReportDemo();
                        break;

                    case "17":
                        RunRaceConditionDemo();
                        break;

                    case "18":
                        RunParallelDemo();
                        break;

                    case "19":
                        RunBatchDemo();
                        break;

                    case "20":
                        RunAsyncDemo();
                        break;

                    case "21":
                        RunIntegrationDemo();
                        break;

                    case "0":
                        Log.Info("Програму завершено.");
                        return;

                    default:
                        Console.WriteLine("Невірний вибір. Спробуйте ще раз.");
                        break;
                }
            }
        }

        // Автоматично оновлює файл з інформацією про те, хто що взяв
        static void AutoSave(ReportService reportService)
        {
            try
            {
                reportService.ExportToCsv(StoragePath);
                Console.WriteLine($"Дані збережено у файл: {StoragePath}");
            }
            catch (ReportException ex)
            {
                // Помилка збереження не скасовує видачу, але фіксується в журналі
                Log.Error("Автозбереження звіту", ex);
                Console.WriteLine($"УВАГА: не вдалося зберегти дані у файл: {ex.Message}");
            }
        }

        // Показує останні записи журналу (повний текст винятків — у лог-файлі)
        static void ShowLog(int count)
        {
            Console.WriteLine($"\n--- ЖУРНАЛ ПОДІЙ ({LogPath}) ---");
            var records = Log.ReadLast(count);

            if (records.Count == 0)
            {
                Console.WriteLine("Журнал порожній або недоступний.");
                return;
            }

            foreach (var record in records)
            {
                Console.WriteLine(record);
            }
            Console.WriteLine("(повний текст винятків дивіться у файлі журналу)");
        }

        // 7. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ЛР №3)

        static void RunDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ =====");
            Log.Info("Запуск демонстраційного сценарію.");

            // Окремий сервіс, щоб демонстрація не змінювала дані основного меню
            var service = new LibraryService();
            var reports = new ReportService(service);

            var reader = new Reader { Name = "Леся Українка" };
            service.AddReader(reader);
            var book = new Book("Лісова пісня", "Леся Українка", 200);
            var magazine = new Magazine("National Geographic", 5);
            service.AddItem(book);
            service.AddItem(magazine);

            Console.WriteLine("\n--- ЧАСТИНА 1. Коректна ситуація ---");
            Step("1.1 Коректна видача книги", () =>
            {
                service.BorrowItem(reader.Id, book.Id);
                Console.WriteLine("  Успіх! Книгу видано.");
            });

            Console.WriteLine("\n--- ЧАСТИНА 2. Помилки, перехоплені централізованим обробником ---");
            Step("2.1 Книга з від'ємною кількістю сторінок", () =>
                new Book("Тест", "Автор", -5));
            Step("2.2 Журнал з порожньою назвою", () =>
                new Magazine("   ", 1));
            Step("2.3 Повторна видача вже виданої книги", () =>
                service.BorrowItem(reader.Id, book.Id));
            Step("2.4 Видача неіснуючому читачу", () =>
                service.BorrowItem(999, magazine.Id));
            Step("2.5 Видача неіснуючого матеріалу", () =>
                service.BorrowItem(reader.Id, 999));
            Step("2.6 Збереження звіту у неіснуючу директорію (технічна помилка)", () =>
                reports.ExportToCsv(Path.Combine("no_such_dir", "report.csv")));
            Step("2.7 Некоректне введення числа (FormatException)", () =>
                int.Parse("abc"));

            Console.WriteLine("\n--- ЧАСТИНА 3. Система продовжує роботу після помилок ---");
            var extraMagazine = new Magazine("Time", 7);
            service.AddItem(extraMagazine);
            Step("3.1 Видача нового журналу після помилок", () =>
            {
                service.BorrowItem(reader.Id, extraMagazine.Id);
                Console.WriteLine("  Успіх! Журнал видано.");
            });
            Step("3.2 Збереження звіту у папку даних", () =>
            {
                string demoPath = Path.Combine(StorageFolder, "demo_report.csv");
                int saved = reports.ExportToCsv(demoPath);
                Console.WriteLine($"  Звіт збережено: {demoPath} (записів: {saved}).");
            });

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine(reports.GetSummary());
            Console.WriteLine("Усі помилки перехоплено, програма продовжила роботу.");
            Log.Info("Демонстраційний сценарій завершено.");

            ShowLog(25);
        }

        // Показує останні записи журналу подій предметної області
        static void ShowEventJournal(int count)
        {
            Console.WriteLine($"\n--- ЖУРНАЛ ПОДІЙ ПРЕДМЕТНОЇ ОБЛАСТІ ({EventsJournalPath}) ---");
            var records = EventsJournal.ReadLast(count);

            if (records.Count == 0)
            {
                Console.WriteLine("Журнал подій порожній або недоступний.");
                return;
            }

            foreach (var record in records)
            {
                Console.WriteLine(record);
            }
        }

        static void PrintItems(string caption, List<LibraryItem> items)
        {
            Console.WriteLine($"\n--- {caption} ---");
            if (items.Count == 0)
            {
                Console.WriteLine("  Нічого не знайдено.");
                return;
            }

            foreach (var item in items)
            {
                Console.WriteLine("  " + item.GetInfo());
            }
        }

        // Призначає ID елементу (потрібно для окремої колекції без репозиторію)
        static T Numbered<T>(T item) where T : Entity
        {
            item.Id = IdGenerator.GetNextId();
            return item;
        }

        // Метод працює з контрактом IRepository<T> і не знає, яка саме реалізація під ним
        static void PrintRepository(IRepository<LibraryItem> repository)
        {
            foreach (var item in repository.GetAll())
            {
                Console.WriteLine("  " + item.GetInfo());
            }
        }

        // 9. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ПР №5)

        static void RunInterfacesDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ ПР №5 =====");
            Log.Info("Запуск демонстраційного сценарію ПР №5.");

            var service = new LibraryService();
            var reader = new Reader { Name = "Леся Українка" };
            var book = new Book("Лісова пісня", "Леся Українка", 200);
            var secondBook = new Book("Захар Беркут", "Іван Франко", 250);
            service.AddReader(reader);
            service.AddItem(book);
            service.AddItem(secondBook);

            Console.WriteLine("\n--- ЧАСТИНА 1. Інтерфейси як контракти ---");

            // Контракт INotifier: підписник той самий, реалізація різна
            var memoryNotifier = new MemoryNotifier();
            var memoryNotifications = new NotificationSubscriber(service, memoryNotifier);
            Step("1.1 INotifier: повідомлення накопичуються в пам'яті (MemoryNotifier)", () =>
            {
                service.BorrowItem(reader.Id, book.Id);
                Console.WriteLine($"  Отримано повідомлень: {memoryNotifier.Messages.Count}");
                foreach (var message in memoryNotifier.Messages)
                {
                    Console.WriteLine("  -> " + message);
                }
            });

            memoryNotifications.Detach();
            var consoleNotifications = new NotificationSubscriber(service, new ConsoleNotifier("  "));
            Step("1.2 INotifier: та сама логіка, інша реалізація (ConsoleNotifier) — повідомлення в консолі", () =>
                service.BorrowItem(reader.Id, secondBook.Id));

            // Контракт ILogger: SafeExecutor працює з будь-якою реалізацією журналу
            Step("1.3 ILogger: SafeExecutor із ConsoleLogger замість файлового Logger", () =>
            {
                var consoleExecutor = new SafeExecutor(new ConsoleLogger());
                consoleExecutor.Execute("Видача неіснуючого матеріалу", () =>
                    service.BorrowItem(reader.Id, 999));
            });
            consoleNotifications.Detach();

            // Контракт IRepository<T>
            Step("1.4 IRepository<T>: метод PrintRepository працює через контракт", () =>
            {
                IRepository<LibraryItem> repository = new Repository<LibraryItem>();
                repository.Add(new Book("Кобзар", "Тарас Шевченко", 720));
                repository.Add(new Magazine("Forbes Україна", 12));
                PrintRepository(repository);
            });

            Console.WriteLine("\n--- ЧАСТИНА 2. Власна колекція EntityCollection<T> і foreach ---");
            var collection = new EntityCollection<LibraryItem>();

            Step("2.1 Додавання елементів і перебір через foreach", () =>
            {
                collection.Add(Numbered(new Book("1984", "Джордж Орвелл", 328)));
                collection.Add(Numbered(new Book("Кобзар", "Тарас Шевченко", 720)));
                collection.Add(Numbered(new Magazine("National Geographic", 5)));
                Console.WriteLine($"  Елементів у колекції: {collection.Count}");

                foreach (var item in collection)
                {
                    Console.WriteLine("  " + item.GetInfo());
                }
            });

            Step("2.2 Повторний перебір дає той самий результат (кожен foreach має власний ітератор)", () =>
            {
                int first = 0;
                int second = 0;
                foreach (var item in collection) first++;
                foreach (var item in collection) second++;
                Console.WriteLine($"  Перший перебір: {first}, другий перебір: {second}");
            });

            Step("2.3 Колекція сумісна з LINQ, бо реалізує IEnumerable<T>", () =>
            {
                int books = collection.Where(i => i is Book).Count();
                Console.WriteLine($"  Книг у колекції: {books}");
                foreach (var item in collection.OrderBy(i => i.Title))
                {
                    Console.WriteLine("  " + item.Title);
                }
            });

            Step("2.4 Сховище репозиторію — власна колекція", () =>
            {
                IRepository<LibraryItem> repository = new Repository<LibraryItem>();
                bool isCollection = repository.GetAll() is EntityCollection<LibraryItem>;
                Console.WriteLine($"  GetAll() повертає EntityCollection<LibraryItem>: {isCollection}");
            });

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine("Сервіси залежать від інтерфейсів ILogger, INotifier, IRepository<T>,");
            Console.WriteLine("а перебір колекції працює через IEnumerable<T> та yield return.");
            Log.Info("Демонстраційний сценарій ПР №5 завершено.");
        }

        // 10. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ЛР №5)

        static void RunCollectionDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ ЛР №5 =====");
            Log.Info("Запуск демонстраційного сценарію ЛР №5.");

            var collection = new EntityCollection<LibraryItem>();
            var kobzar = Numbered(new Book("Кобзар", "Тарас Шевченко", 720));

            Console.WriteLine("\n--- ЧАСТИНА 1. Додавання елементів ---");
            Step("1.1 Додавання п'яти матеріалів у колекцію", () =>
            {
                collection.Add(Numbered(new Book("1984", "Джордж Орвелл", 328)));
                collection.Add(kobzar);
                collection.Add(Numbered(new Book("Тіні забутих предків", "Михайло Коцюбинський", 160)));
                collection.Add(Numbered(new Magazine("Forbes Україна", 12)));
                collection.Add(Numbered(new Magazine("National Geographic", 5)));
                Console.WriteLine($"  Елементів у колекції: {collection.Count}");
            });

            Console.WriteLine("\n--- ЧАСТИНА 2. Перебір через foreach ---");
            Step("2.1 Перебір усіх елементів із нумерацією", () =>
            {
                int number = 1;
                foreach (var item in collection)
                {
                    Console.WriteLine($"  {number++}. {item.GetInfo()}");
                }
            });

            Console.WriteLine("\n--- ЧАСТИНА 3. Пошук і фільтрація ---");
            Step("3.1 Пошук за ID (елемент існує)", () =>
            {
                var found = collection.GetById(kobzar.Id);
                Console.WriteLine(found != null ? $"  Знайдено: {found.GetInfo()}" : "  Не знайдено");
            });

            Step("3.2 Пошук за ID (елемента немає)", () =>
            {
                var found = collection.GetById(9999);
                Console.WriteLine(found != null ? $"  Знайдено: {found.GetInfo()}" : "  Не знайдено: елемента з ID 9999 немає");
            });

            Step("3.3 Фільтрація: книги, у яких понад 300 сторінок", () =>
            {
                foreach (var item in collection.Filter(i => i is Book b && b.Pages > 300))
                {
                    Console.WriteLine("  " + item.GetInfo());
                }
            });

            Step("3.4 Відкладене виконання: запит створено до додавання нового журналу", () =>
            {
                var magazines = collection.Filter(i => i is Magazine);
                Console.WriteLine($"  Запит створено. Журналів у колекції зараз: {collection.Count(i => i is Magazine)}");

                collection.Add(Numbered(new Magazine("Time", 7)));
                Console.WriteLine("  Додано журнал 'Time'. Результат запиту:");
                foreach (var item in magazines)
                {
                    Console.WriteLine("  " + item.GetInfo());
                }
            });

            Console.WriteLine("\n--- ЧАСТИНА 4. Зворотний перебір (другий ітератор) ---");
            Step("4.1 Останні додані матеріали першими", () =>
            {
                foreach (var item in collection.Reversed())
                {
                    Console.WriteLine("  " + item.Title);
                }
            });

            Console.WriteLine("\n--- ЧАСТИНА 5. Колекція як основне сховище у бізнес-сценарії ---");
            var service = new LibraryService();
            var reader = new Reader { Name = "Леся Українка" };
            var libraryBook = new Book("Лісова пісня", "Леся Українка", 200);
            service.AddReader(reader);
            service.AddItem(libraryBook);
            service.AddItem(new Book("Захар Беркут", "Іван Франко", 250));
            service.AddItem(new Magazine("Forbes Україна", 12));

            Step("5.1 Репозиторій зберігає сутності у власній колекції, пошук іде через Filter", () =>
            {
                IRepository<LibraryItem> repository = new Repository<LibraryItem>();
                repository.Add(new Book("Кобзар", "Тарас Шевченко", 720));
                repository.Add(new Magazine("Forbes Україна", 12));
                foreach (var item in repository.Find(i => i is Magazine))
                {
                    Console.WriteLine("  " + item.GetInfo());
                }
            });

            Step("5.2 Сервіс: пошук матеріалів за назвою через колекцію-сховище", () =>
                PrintItems("Назва містить \"а\"", service.FindItems(i => i.Title.IndexOf("а", StringComparison.OrdinalIgnoreCase) >= 0)));

            Step("5.3 Сервіс: видача книги і перебір доступних матеріалів", () =>
            {
                service.BorrowItem(reader.Id, libraryBook.Id);
                PrintItems("Доступні після видачі", service.GetAllAvailableItems());
            });

            Console.WriteLine("\n--- ЧАСТИНА 6. Типова помилка ітерації ---");
            int countBefore = collection.Count;
            Step("6.1 Зміна колекції під час foreach (InvalidOperationException)", () =>
            {
                foreach (var item in collection)
                {
                    collection.Add(Numbered(new Magazine("Зайвий", 1)));
                }
            });
            Step("6.2 Система продовжує працювати після помилки", () =>
                Console.WriteLine($"  Елементів було: {countBefore}, зараз: {collection.Count}"));

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine("Власна колекція підтримує додавання, пошук, фільтрацію та foreach,");
            Console.WriteLine("а репозиторій і сервіс використовують її як основне сховище.");
            Log.Info("Демонстраційний сценарій ЛР №5 завершено.");
        }

        // 11. АНАЛІТИКА LINQ (ПР №6)

        // Виводить результати всіх аналітичних запитів по даних переданого сервісу
        static void PrintAnalytics(LibraryAnalytics analytics)
        {
            Console.WriteLine("\n--- Запит 1. Фільтрація: книги понад 300 сторінок ---");
            foreach (var b in analytics.GetBooksLongerThan(300))
                Console.WriteLine("  " + b.GetInfo());

            Console.WriteLine("\n--- Запит 2. Сортування: книги за кількістю сторінок (спадання) ---");
            foreach (var b in analytics.GetBooksByPagesDescending())
                Console.WriteLine($"  {b.Pages,5} стор. — {b.Title}");

            Console.WriteLine("\n--- Запит 3. Проєкція: картки матеріалів ---");
            foreach (var card in analytics.GetItemCards())
                Console.WriteLine("  " + card);

            Console.WriteLine("\n--- Запит 4. Агрегування: статистика за сторінками книг ---");
            var pages = analytics.GetPagesStatistics();
            if (pages.BooksCount == 0)
            {
                Console.WriteLine("  Книг немає — статистику побудувати неможливо.");
            }
            else
            {
                Console.WriteLine($"  Книг: {pages.BooksCount}, сторінок разом: {pages.TotalPages}, " +
                                  $"середнє: {pages.AveragePages:F1}, мін: {pages.MinPages}, макс: {pages.MaxPages}");
            }

            Console.WriteLine("\n--- Запит 5. З'єднання: звіт про видачі (join) ---");
            var loans = analytics.GetLoanReport();
            if (loans.Count == 0)
                Console.WriteLine("  Видач ще не було.");
            foreach (var row in loans)
                Console.WriteLine($"  {row.IssueDate:yyyy-MM-dd HH:mm} | '{row.ItemTitle}' -> {row.ReaderName}");

            Console.WriteLine("\n--- Запит 6. Групування за типом матеріалу + підсумки ---");
            foreach (var s in analytics.GetStatisticsByType())
            {
                string avg = s.AveragePages.HasValue ? $", середнє сторінок: {s.AveragePages.Value:F1}" : "";
                Console.WriteLine($"  {s.TypeName}: всього {s.Total}, доступно {s.Available}, видано {s.Borrowed}{avg}");
            }

            Console.WriteLine("\n--- Запит 7. Групування видач за читачем ---");
            var activity = analytics.GetReaderActivity();
            if (activity.Count == 0)
                Console.WriteLine("  Видач ще не було.");
            foreach (var a in activity)
                Console.WriteLine($"  {a.ReaderName}: видач {a.LoansCount}, остання {a.LastIssue:yyyy-MM-dd HH:mm}");
        }

        // 12. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ПР №6)

        static void RunLinqDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ ПР №6 (LINQ) =====");
            Log.Info("Запуск демонстраційного сценарію ПР №6.");

            // Окремий сервіс з набором даних, на якому запити дають змістовні результати
            var service = new LibraryService();
            var analytics = new LibraryAnalytics(service);

            var lesya = new Reader { Name = "Леся Українка" };
            var franko = new Reader { Name = "Іван Франко" };
            var kotsiubynsky = new Reader { Name = "Михайло Коцюбинський" };
            service.AddReader(lesya);
            service.AddReader(franko);
            service.AddReader(kotsiubynsky);

            var orwell = new Book("1984", "Джордж Орвелл", 328);
            var kobzar = new Book("Кобзар", "Тарас Шевченко", 720);
            var shadows = new Book("Тіні забутих предків", "Михайло Коцюбинський", 160);
            var forest = new Book("Лісова пісня", "Леся Українка", 200);
            var zakhar = new Book("Захар Беркут", "Іван Франко", 250);
            var forbes = new Magazine("Forbes Україна", 12);
            var geographic = new Magazine("National Geographic", 5);
            foreach (var item in new LibraryItem[] { orwell, kobzar, shadows, forest, zakhar, forbes, geographic })
                service.AddItem(item);

            service.BorrowItem(lesya.Id, kobzar.Id);
            service.BorrowItem(lesya.Id, forbes.Id);
            service.BorrowItem(franko.Id, orwell.Id);
            service.BorrowItem(kotsiubynsky.Id, zakhar.Id);
            service.BorrowItem(lesya.Id, shadows.Id);

            Console.WriteLine("\n--- ЧАСТИНА 1. Аналітичні запити ---");
            Step("1.1 Усі запити на тестових даних (фільтрація, сортування, проєкція, агрегування, join, групування)", () =>
                PrintAnalytics(analytics));

            Console.WriteLine("\n--- ЧАСТИНА 2. Відкладене виконання та матеріалізація ---");

            // Лічильник викликів показує, скільки разів реально виконувався запит
            var source = new List<LibraryItem> { orwell, kobzar, forbes };
            int calls = 0;

            // Select із побічним ефектом: лічильник росте щоразу, коли запит справді проходить по елементах
            var deferred = source.Select(i => { calls++; return i.Title; });

            Step("2.1 Запит створено, але НЕ виконано (відкладене виконання)", () =>
                Console.WriteLine($"  Елементів у джерелі: {source.Count}, обчислень запиту: {calls}"));

            Step("2.2 Кожен перебір відкладеного запиту виконує його заново", () =>
            {
                foreach (var t in deferred) { }
                Console.WriteLine($"  Після першого foreach обчислень: {calls}");
                foreach (var t in deferred) { }
                Console.WriteLine($"  Після другого foreach обчислень: {calls}");
            });

            Step("2.3 ToList() виконує запит один раз і зберігає результат (матеріалізація)", () =>
            {
                calls = 0;
                var materialized = deferred.ToList();
                Console.WriteLine($"  Після ToList() обчислень: {calls}, у списку: {materialized.Count}");
                foreach (var t in materialized) { }
                foreach (var t in materialized) { }
                Console.WriteLine($"  Після двох перебірів списку обчислень: {calls} (запит більше не виконується)");
            });

            Step("2.4 Зміна джерела: відкладений запит бачить нові дані, ToList() — ні", () =>
            {
                var booksQuery = source.OfType<Book>().Where(b => b.Pages > 100);   // відкладений
                var booksSnapshot = booksQuery.ToList();                            // знімок

                Console.WriteLine($"  До додавання: запит = {booksQuery.Count()}, знімок = {booksSnapshot.Count}");
                source.Add(forest);
                source.Add(zakhar);
                Console.WriteLine($"  Після додавання двох книг: запит = {booksQuery.Count()}, знімок = {booksSnapshot.Count}");
            });

            Step("2.5 Метод аналітики GetBooksLongerThan повертає відкладений запит, GetBooksByPagesDescending — вже список", () =>
            {
                var lazy = analytics.GetBooksLongerThan(300);
                var ready = analytics.GetBooksByPagesDescending();
                Console.WriteLine($"  Тип першого: {lazy.GetType().Name}");
                Console.WriteLine($"  Тип другого: {ready.GetType().Name}");
            });

            Console.WriteLine("\n--- ЧАСТИНА 3. Типові помилки LINQ ---");
            Step("3.1 Average() на порожній послідовності (InvalidOperationException)", () =>
            {
                var empty = new List<Book>();
                double avg = empty.Average(b => b.Pages);
                Console.WriteLine(avg);
            });

            Step("3.2 Безпечний варіант: Any() або DefaultIfEmpty() перед агрегуванням", () =>
            {
                var empty = new List<Book>();
                double avg = empty.Any() ? empty.Average(b => b.Pages) : 0;
                double avgSafe = empty.Select(b => (double)b.Pages).DefaultIfEmpty(0).Average();
                Console.WriteLine($"  Any(): {avg}, DefaultIfEmpty(0): {avgSafe}");

                var pagesOnEmpty = new LibraryAnalytics(new LibraryService()).GetPagesStatistics();
                Console.WriteLine($"  GetPagesStatistics() для порожньої бібліотеки: книг {pagesOnEmpty.BooksCount}");
            });

            Step("3.3 Single() знаходить більше одного елемента (InvalidOperationException), FirstOrDefault() — ні", () =>
            {
                var first = source.FirstOrDefault(i => i is Book);
                Console.WriteLine($"  FirstOrDefault: {first?.Title}");
                var single = source.Single(i => i is Book);
                Console.WriteLine(single.Title);
            });

            Step("3.4 Система продовжує працювати після помилок LINQ", () =>
                Console.WriteLine("  " + new ReportService(service).GetSummary()));

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine("Реалізовано 7 LINQ-запитів: Where, OrderBy, Select, агрегати, Join, два GroupBy.");
            Console.WriteLine("Відкладений запит виконується під час перебору, ToList() фіксує результат одразу.");
            Log.Info("Демонстраційний сценарій ПР №6 завершено.");
        }

        // 13. АНАЛІТИЧНИЙ ЗВІТ (ЛР №6)

        // Формує звіт, виводить його в консоль і зберігає у файл
        static void ShowAndSaveAnalyticalReport(LibraryAnalytics analytics, ReportService reports, string path)
        {
            var lines = new AnalyticalReportBuilder(analytics).Build();

            Console.WriteLine();
            foreach (var line in lines)
                Console.WriteLine(line);

            reports.SaveLines(path, lines);
            Console.WriteLine($"\nЗвіт збережено у файл: {Path.GetFullPath(path)}");
            Log.Info($"Аналітичний звіт збережено: {Path.GetFullPath(path)} (рядків: {lines.Count}).");
        }

        static void RunAnalyticalReportDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ ЛР №6 =====");
            Log.Info("Запуск демонстраційного сценарію ЛР №6.");

            Console.WriteLine("\n--- ЧАСТИНА 1. Звіт для порожньої бібліотеки (без помилок) ---");
            Step("1.1 Звіт без даних", () =>
            {
                var emptyService = new LibraryService();
                var lines = new AnalyticalReportBuilder(new LibraryAnalytics(emptyService)).Build();
                foreach (var line in lines)
                    Console.WriteLine(line);
            });

            Console.WriteLine("\n--- ЧАСТИНА 2. Звіт для заповненої бібліотеки ---");
            var service = new LibraryService();
            var analytics = new LibraryAnalytics(service);
            var reports = new ReportService(service);

            var lesya = new Reader { Name = "Леся Українка" };
            var franko = new Reader { Name = "Іван Франко" };
            var kotsiubynsky = new Reader { Name = "Михайло Коцюбинський" };
            service.AddReader(lesya);
            service.AddReader(franko);
            service.AddReader(kotsiubynsky);

            var orwell = new Book("1984", "Джордж Орвелл", 328);
            var kobzar = new Book("Кобзар", "Тарас Шевченко", 720);
            var shadows = new Book("Тіні забутих предків", "Михайло Коцюбинський", 160);
            var forest = new Book("Лісова пісня", "Леся Українка", 200);
            var zakhar = new Book("Захар Беркут", "Іван Франко", 250);
            var moses = new Book("Мойсей", "Іван Франко", 130);
            var forbes = new Magazine("Forbes Україна", 12);
            var geographic = new Magazine("National Geographic", 5);
            foreach (var item in new LibraryItem[] { orwell, kobzar, shadows, forest, zakhar, moses, forbes, geographic })
                service.AddItem(item);

            service.BorrowItem(lesya.Id, kobzar.Id);
            service.BorrowItem(lesya.Id, forbes.Id);
            service.BorrowItem(lesya.Id, shadows.Id);
            service.BorrowItem(franko.Id, orwell.Id);
            service.BorrowItem(kotsiubynsky.Id, zakhar.Id);

            Step("2.1 Аналітичний звіт у консоль і у файл", () =>
                ShowAndSaveAnalyticalReport(analytics, reports, Path.Combine(StorageFolder, "analytics_demo_report.txt")));

            Console.WriteLine("\n--- ЧАСТИНА 3. Звіт реагує на зміну даних ---");
            Step("3.1 Ще одна видача — і показники змінюються", () =>
            {
                service.BorrowItem(franko.Id, moses.Id);
                var lines = new AnalyticalReportBuilder(analytics).Build();
                foreach (var line in lines.Where(l => l.Contains("Завантаженість") || l.Contains("Усього видач") || l.Contains("Найактивніший")))
                    Console.WriteLine(line);
            });

            Console.WriteLine("\n--- ЧАСТИНА 4. Помилка збереження не зупиняє систему ---");
            Step("4.1 Збереження звіту у неіснуючу директорію", () =>
                ShowAndSaveAnalyticalReport(analytics, reports, Path.Combine("no_such_dir", "report.txt")));
            Step("4.2 Система продовжує працювати", () =>
                Console.WriteLine("  " + reports.GetSummary()));

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine("Звіт будується на LINQ: GroupBy, Count, Sum, Average, Max, Min.");
            Log.Info("Демонстраційний сценарій ЛР №6 завершено.");
        }

        // 14. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ЛР №7)

        static void RunRaceConditionDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ ЛР №7 =====");
            Log.Info("Запуск демонстраційного сценарію ЛР №7.");

            List<string> lines = null;

            Step("1. Конкурентні сценарії: без синхронізації та з нею", () =>
            {
                lines = RaceDemo.BuildReport();
                foreach (var line in lines)
                    Console.WriteLine(line);
            });

            if (lines != null)
            {
                Step("2. Збереження звіту у файл", () =>
                {
                    new ReportService(new LibraryService()).SaveLines(RaceReportPath, lines);
                    Console.WriteLine($"  Звіт збережено: {Path.GetFullPath(RaceReportPath)}");
                });
            }

            Log.Info("Демонстраційний сценарій ЛР №7 завершено.");
        }

        // 15. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ПР №7)

        static void PrintRun(ParallelRunResult r)
        {
            Console.WriteLine($"  Очікувано: {r.Expected}, збережено: {r.Stored}, помилок у потоках: {r.Errors}");
            foreach (var problem in r.Problems)
                Console.WriteLine("  Проблема: " + problem);
            Console.WriteLine(r.IsCorrect ? "  Результат: КОРЕКТНО" : "  Результат: ПОМИЛКА (race condition)");
        }

        static void RunParallelDemo()
        {
            const int count = 2000;
            const int degree = 8;

            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ ПР №7 =====");
            Console.WriteLine($"Логічних процесорів: {Environment.ProcessorCount}. Race condition ймовірнісна:");
            Console.WriteLine("якщо без синхронізації помилка не проявилась, запустіть сценарій ще раз.");
            Log.Info("Запуск демонстраційного сценарію ПР №7.");

            Console.WriteLine("\n--- ЧАСТИНА 1. До синхронізації (UseLocking = false) ---");
            Step($"1.1 Паралельне додавання {count} матеріалів ({degree} потоків)", () =>
                PrintRun(ParallelOps.AddItemsParallel(false, count, degree)));
            Step($"1.2 Паралельне створення {count} зв'язків читач-матеріал", () =>
                PrintRun(ParallelOps.CreateLinksParallel(false, count, degree)));

            Console.WriteLine("\n--- ЧАСТИНА 2. Після синхронізації (UseLocking = true, lock) ---");
            Step($"2.1 Паралельне додавання {count} матеріалів ({degree} потоків)", () =>
                PrintRun(ParallelOps.AddItemsParallel(true, count, degree)));
            Step($"2.2 Паралельне створення {count} зв'язків читач-матеріал", () =>
                PrintRun(ParallelOps.CreateLinksParallel(true, count, degree)));

            Console.WriteLine("\n--- ЧАСТИНА 3. Task Parallel Library ---");
            Step("3.1 Чотири задачі Task<int> додають по 250 журналів, результати збирає Task.WaitAll", () =>
            {
                var service = new LibraryService { UseLocking = true };
                int reported = ParallelOps.AddItemsInTasks(service, 4, 250);
                var result = new ParallelRunResult
                {
                    Expected = 1000,
                    Stored = service.GetAllItems().Count,
                    Problems = ParallelOps.VerifyConsistency(service)
                };
                Console.WriteLine($"  Задачі повідомили про додавання: {reported}");
                PrintRun(result);
            });

            Console.WriteLine("\n--- ЧАСТИНА 4. Скасування через CancellationToken ---");
            Step("4.1 Скасування через ThrowIfCancellationRequested (задача переходить у стан Canceled)", () =>
            {
                var service = new LibraryService { UseLocking = true };
                var progress = new ImportProgress();

                using (var cts = new CancellationTokenSource())
                {
                    var task = Task.Run(() => ParallelOps.ImportItems(service, 500, 5, cts.Token, progress, true), cts.Token);
                    cts.CancelAfter(100);

                    try
                    {
                        task.Wait();
                        Console.WriteLine("  Задача встигла завершитись до скасування.");
                    }
                    catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OperationCanceledException))
                    {
                        Console.WriteLine("  Отримано OperationCanceledException: імпорт скасовано.");
                    }

                    Console.WriteLine($"  Стан задачі: {task.Status}");
                }

                Console.WriteLine($"  Оброблено: {progress.Processed} з 500, у системі матеріалів: {service.GetAllItems().Count}");
                var problems = ParallelOps.VerifyConsistency(service);
                Console.WriteLine(problems.Count == 0 && progress.Processed == service.GetAllItems().Count
                    ? "  Дані узгоджені: кожен оброблений матеріал збережено повністю."
                    : "  УВАГА: дані неузгоджені.");
            });

            Step("4.2 Контрольоване завершення без винятку (IsCancellationRequested)", () =>
            {
                var service = new LibraryService { UseLocking = true };
                var progress = new ImportProgress();

                using (var cts = new CancellationTokenSource())
                {
                    var task = Task.Run(() => ParallelOps.ImportItems(service, 500, 5, cts.Token, progress, false));
                    cts.CancelAfter(100);

                    int processed = task.Result;
                    Console.WriteLine($"  Стан задачі: {task.Status}, оброблено: {processed} з 500");
                }

                Console.WriteLine($"  У системі матеріалів: {service.GetAllItems().Count}");
            });

            Step("4.3 Токен скасований ще до запуску: задача не починає роботу", () =>
            {
                var service = new LibraryService { UseLocking = true };
                var progress = new ImportProgress();

                using (var cts = new CancellationTokenSource())
                {
                    cts.Cancel();
                    var task = Task.Run(() => ParallelOps.ImportItems(service, 500, 5, cts.Token, progress, true), cts.Token);

                    try
                    {
                        task.Wait();
                    }
                    catch (AggregateException)
                    {
                        Console.WriteLine($"  Стан задачі: {task.Status}, оброблено: {progress.Processed}");
                    }
                }
            });

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine("Без синхронізації паралельні додавання та створення зв'язків втрачають дані або псують стан.");
            Console.WriteLine("З lock результат збігається з очікуваним і проходить перевірку узгодженості.");
            Console.WriteLine("TPL (Task, Parallel.For) та CancellationToken дозволяють запускати і зупиняти паралельні задачі контрольовано.");
            Log.Info("Демонстраційний сценарій ПР №7 завершено.");
        }

        // 16. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ЛР №8)

        static List<LibraryItem> BuildSampleItems(int count)
        {
            var items = new List<LibraryItem>();
            for (int i = 1; i <= count; i++)
            {
                if (i % 4 == 0)
                    items.Add(new Magazine("Журнал " + i, i));
                else
                    items.Add(new Book("Книга " + i, "Автор " + (i % 5 + 1), 100 + i * 3));
            }
            return items;
        }

        static void DrainMessages(BatchProcessor processor)
        {
            string message;
            while (processor.TryTakeMessage(out message))
                Console.WriteLine("  " + message);
        }

        static string StatusName(TaskStatus status)
        {
            switch (status)
            {
                case TaskStatus.RanToCompletion: return "завершено";
                case TaskStatus.Canceled: return "скасовано";
                case TaskStatus.Faulted: return "помилка";
                default: return status.ToString();
            }
        }

        // Запускає пакетну обробку, показує проміжний прогрес і підсумок.
        // cancelAfterMs < 0 — без скасування; faultyBatch < 0 — без збою.
        static void RunBatchScenario(int itemCount, int batchSize, int delayMs, int cancelAfterMs, int faultyBatch)
        {
            var items = BuildSampleItems(itemCount);
            var processor = new BatchProcessor();
            var timer = Stopwatch.StartNew();
            List<Task> tasks;

            using (var cts = new CancellationTokenSource())
            {
                tasks = processor.Start(items, batchSize, delayMs, cts.Token, faultyBatch);

                bool cancelSent = false;
                while (!tasks.All(task => task.IsCompleted))
                {
                    DrainMessages(processor);
                    Console.WriteLine($"  ... оброблено {processor.Processed} з {itemCount} ({timer.ElapsedMilliseconds} мс)");

                    if (cancelAfterMs >= 0 && !cancelSent && timer.ElapsedMilliseconds >= cancelAfterMs)
                    {
                        Console.WriteLine("  >>> Запит на скасування: cts.Cancel()");
                        cts.Cancel();
                        cancelSent = true;
                    }

                    Thread.Sleep(100);
                }

                DrainMessages(processor);
            }

            timer.Stop();

            // Спостерігаємо винятки задач, щоб вони не залишились необробленими; стани виводимо нижче
            try
            {
                Task.WaitAll(tasks.ToArray());
            }
            catch (AggregateException)
            {
            }

            Console.WriteLine("\n  Підсумок по пакетах:");
            for (int i = 0; i < tasks.Count; i++)
            {
                Console.WriteLine($"    Пакет {i + 1}: {StatusName(tasks[i].Status)}, опрацьовано {processor.GetBatchProcessed(i + 1)} з {Math.Min(batchSize, itemCount - i * batchSize)}");
                if (tasks[i].IsFaulted)
                    Console.WriteLine("      Причина: " + tasks[i].Exception.InnerException.Message);
            }

            var cards = processor.GetCards();
            Console.WriteLine($"\n  Опрацьовано матеріалів: {processor.Processed} з {itemCount}, збережено проміжних результатів: {cards.Count}");
            Console.WriteLine(processor.Processed == cards.Count
                ? "  Дані узгоджені: кожен лічильник відповідає збереженому результату."
                : "  УВАГА: дані неузгоджені.");
            Console.WriteLine($"  Час: {timer.ElapsedMilliseconds} мс (послідовна обробка зайняла б близько {itemCount * delayMs} мс)");
        }

        static void RunBatchDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ ЛР №8 =====");
            Console.WriteLine("Операція: пакетна «обробка» матеріалів (80 шт., 8 пакетів по 10, 60 мс на матеріал).");
            Log.Info("Запуск демонстраційного сценарію ЛР №8.");

            Console.WriteLine("\n--- ЧАСТИНА 1. Паралельна обробка без скасування ---");
            Step("1.1 Усі 8 пакетів виконуються паралельно через Task.Run", () =>
                RunBatchScenario(80, 10, 60, -1, -1));

            Console.WriteLine("\n--- ЧАСТИНА 2. Кероване скасування ---");
            Step("2.1 Скасування через 300 мс: задачі зупиняються, програма не падає", () =>
                RunBatchScenario(80, 10, 60, 300, -1));

            Console.WriteLine("\n--- ЧАСТИНА 3. Збій в одній задачі ---");
            Step("3.1 Пакет 4 завершується помилкою, решта пакетів працює далі", () =>
                RunBatchScenario(80, 10, 60, -1, 3));

            Console.WriteLine("\n--- ЧАСТИНА 4. Система працює після скасування і збою ---");
            Step("4.1 Нова обробка з новим CancellationTokenSource завершується повністю", () =>
                RunBatchScenario(16, 4, 10, -1, -1));

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine("Пакети виконуються паралельно як окремі Task, прогрес видно під час роботи.");
            Console.WriteLine("Скасування через CancellationToken зупиняє задачі без аварійного завершення програми.");
            Log.Info("Демонстраційний сценарій ЛР №8 завершено.");
        }

        // 17. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ПР №8)

        // Меню синхронне, тому дочікуємося async-сценарію лише тут, на самій межі.
        // У консольному застосунку немає SynchronizationContext, тож deadlock неможливий;
        // усередині сценарію блокуючі виклики (.Result, .Wait()) не використовуються.
        static void RunAsyncDemo()
        {
            RunAsyncDemoAsync().GetAwaiter().GetResult();
        }

        static Task<bool> StepAsync(string title, Func<Task> action)
        {
            Console.WriteLine($"\n>>> {title}");
            return Executor.ExecuteAsync(title, action);
        }

        // Виконує роботу, поки паралельно працює «серцебиття»: якщо воно спрацьовує, потік не заблоковано очікуванням
        static async Task<int> WithHeartbeatAsync(Func<Task> work)
        {
            int ticks = 0;

            using (var stop = new CancellationTokenSource())
            {
                var heartbeat = Task.Run(async () =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        Interlocked.Increment(ref ticks);
                        await Task.Delay(20);
                    }
                });

                try
                {
                    await work();
                }
                finally
                {
                    stop.Cancel();
                    await heartbeat;
                }
            }

            return ticks;
        }

        static async Task RunAsyncDemoAsync()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ ПР №8 (async/await) =====");
            Log.Info("Запуск демонстраційного сценарію ПР №8.");

            var service = new LibraryService();
            var asyncService = new AsyncLibraryService(service);

            var reader = new Reader { Name = "Леся Українка" };
            var kobzar = new Book("Кобзар", "Тарас Шевченко", 720);
            var orwell = new Book("1984", "Джордж Орвелл", 328);
            var magazine = new Magazine("Forbes Україна", 12);
            service.AddReader(reader);
            service.AddItem(kobzar);
            service.AddItem(orwell);
            service.AddItem(magazine);

            var reportLines = new AnalyticalReportBuilder(new LibraryAnalytics(service)).Build();
            string reportPath = Path.Combine(StorageFolder, "async_report.txt");

            Console.WriteLine("\n--- ЧАСТИНА 1. Асинхронне введення/виведення ---");
            await StepAsync("1.1 Запис і читання звіту через async/await (10 мс на рядок)", async () =>
            {
                int ticks = await WithHeartbeatAsync(async () =>
                {
                    await asyncService.SaveReportAsync(reportPath, reportLines, 10, CancellationToken.None);
                    var read = await asyncService.ReadReportAsync(reportPath, CancellationToken.None);
                    Console.WriteLine($"  Записано рядків: {reportLines.Count}, прочитано: {read.Count}");
                });

                Console.WriteLine($"  Під час очікування диска незалежна задача-«серцебиття» спрацювала {ticks} разів: потік не блокувався.");
                Console.WriteLine($"  Файл: {Path.GetFullPath(reportPath)}");
            });

            Console.WriteLine("\n--- ЧАСТИНА 2. Паралельні асинхронні запити ---");
            await StepAsync("2.1 Три зовнішні запити по 300 мс: послідовно та через Task.WhenAll", async () =>
            {
                string[] titles = { "Кобзар", "1984", "Лісова пісня" };
                var timer = Stopwatch.StartNew();

                foreach (var title in titles)
                    Console.WriteLine("  " + await asyncService.LookupExternalCatalogAsync(title, 300, CancellationToken.None));
                long sequentialMs = timer.ElapsedMilliseconds;

                timer.Restart();
                var results = await Task.WhenAll(titles.Select(x => asyncService.LookupExternalCatalogAsync(x, 300, CancellationToken.None)));
                long whenAllMs = timer.ElapsedMilliseconds;

                foreach (var result in results)
                    Console.WriteLine("  " + result);

                Console.WriteLine($"  Послідовно: {sequentialMs} мс, через Task.WhenAll: {whenAllMs} мс");
            });

            Console.WriteLine("\n--- ЧАСТИНА 3. Результати та помилки ---");
            await StepAsync("3.1 Успішна асинхронна видача книги", async () =>
            {
                var loan = await asyncService.BorrowItemAsync(reader.Id, kobzar.Id, 100, CancellationToken.None);
                Console.WriteLine($"  Видано матеріал ID {loan.ItemId} читачу ID {loan.ReaderId}.");
            });

            await StepAsync("3.2 Повторна видача: бізнес-виняток доходить до await", async () =>
                await asyncService.BorrowItemAsync(reader.Id, kobzar.Id, 50, CancellationToken.None));

            await StepAsync("3.3 Видача неіснуючому читачу", async () =>
                await asyncService.BorrowItemAsync(999, orwell.Id, 50, CancellationToken.None));

            await StepAsync("3.4 Читання неіснуючого файлу (технічна помилка)", async () =>
                await asyncService.ReadReportAsync(Path.Combine(StorageFolder, "no_such_file.txt"), CancellationToken.None));

            await StepAsync("3.5 Помилка в async-методі зберігається в Task і виникає лише на await", async () =>
            {
                var task = asyncService.LookupExternalCatalogAsync("", 10, CancellationToken.None);
                Console.WriteLine($"  Метод повернув Task без винятку, стан задачі: {task.Status}");

                try
                {
                    await task;
                }
                catch (ValidationException ex)
                {
                    Console.WriteLine($"  На await отримано {ex.GetType().Name}: {ex.Message}");
                }
            });

            await StepAsync("3.6 Дві задачі з помилкою в Task.WhenAll", async () =>
            {
                var first = asyncService.LookupExternalCatalogAsync("збій А", 50, CancellationToken.None);
                var second = asyncService.LookupExternalCatalogAsync("збій Б", 100, CancellationToken.None);
                var all = Task.WhenAll(first, second);

                try
                {
                    await all;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  await повернув лише перший виняток: {ex.GetType().Name}");
                    Console.WriteLine($"  Усього помилок у Task.WhenAll: {all.Exception.InnerExceptions.Count}");
                }
            });

            Console.WriteLine("\n--- ЧАСТИНА 4. Скасування через CancellationToken ---");
            await StepAsync("4.1 Зовнішній запит на 2000 мс скасовано через 200 мс", async () =>
            {
                using (var cts = new CancellationTokenSource(200))
                {
                    var timer = Stopwatch.StartNew();
                    try
                    {
                        Console.WriteLine("  " + await asyncService.LookupExternalCatalogAsync("Кобзар", 2000, cts.Token));
                    }
                    finally
                    {
                        Console.WriteLine($"  Очікування тривало {timer.ElapsedMilliseconds} мс, а не 2000 мс.");
                    }
                }
            });

            string cancelPath = Path.Combine(StorageFolder, "async_cancelled_report.txt");
            await StepAsync("4.2 Запис звіту скасовано посеред операції (50 мс на рядок, скасування через 300 мс)", async () =>
            {
                using (var cts = new CancellationTokenSource(300))
                {
                    await asyncService.SaveReportAsync(cancelPath, reportLines, 50, cts.Token);
                }
            });
            Console.WriteLine($"  Неповний файл видалено: {!File.Exists(cancelPath)}");

            await StepAsync("4.3 Система працює після скасування і помилок", async () =>
            {
                Console.WriteLine("  " + await asyncService.LookupExternalCatalogAsync("Forbes Україна", 50, CancellationToken.None));
                Console.WriteLine("  " + new ReportService(service).GetSummary());
            });

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine("Асинхронні методи не блокують потік, помилки та скасування обробляються в одному місці — await.");
            Log.Info("Демонстраційний сценарій ПР №8 завершено.");
        }

        // 18. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ЛР №9)

        // Блокуємо лише на межі синхронного меню; усередині сценарію — тільки await
        static void RunIntegrationDemo()
        {
            RunIntegrationDemoAsync().GetAwaiter().GetResult();
        }

        static async Task RunIntegrationDemoAsync()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ ЛР №9 (інтеграція async) =====");
            Log.Info("Запуск демонстраційного сценарію ЛР №9.");

            // Окремий файловий журнал: перевіряємо, що асинхронні операції узгоджуються з логуванням
            string integrationLogPath = Path.Combine(StorageFolder, "integration_log.txt");
            try
            {
                if (File.Exists(integrationLogPath))
                    File.Delete(integrationLogPath);
            }
            catch (Exception)
            {
            }

            var logger = new Logger(integrationLogPath);
            var executor = new SafeExecutor(logger);
            var eventsJournal = new MemoryLogger();
            var notifier = new MemoryNotifier();

            // Усі попередні модулі підключено як і раніше: сервіс, події, підписники, звітність
            var service = new LibraryService { UseLocking = true };
            var notifications = new NotificationSubscriber(service, notifier);
            var journal = new JournalSubscriber(eventsJournal, service);
            var statistics = new StatisticsSubscriber(service);
            var reports = new ReportService(service);
            var workflow = new AsyncLibraryWorkflow(service, reports, logger);

            int passed = 0;
            int failed = 0;
            Action<string, bool> check = (name, ok) =>
            {
                if (ok) passed++; else failed++;
                Console.WriteLine($"  [{(ok ? "OK" : "ПРОВАЛ")}] {name}");
            };

            Func<string, Func<Task>, Task<bool>> run = (stepTitle, action) =>
            {
                Console.WriteLine($"\n>>> {stepTitle}");
                return executor.ExecuteAsync(stepTitle, action);
            };

            var lesya = new Reader { Name = "Леся Українка" };
            var franko = new Reader { Name = "Іван Франко" };
            service.AddReader(lesya);
            service.AddReader(franko);

            var kobzar = new Book("Кобзар", "Тарас Шевченко", 720);
            var orwell = new Book("1984", "Джордж Орвелл", 328);
            var forbes = new Magazine("Forbes Україна", 12);
            var forest = new Book("Лісова пісня", "Леся Українка", 200);
            service.AddItem(kobzar);
            service.AddItem(orwell);
            service.AddItem(forbes);
            service.AddItem(forest);

            string csvPath = Path.Combine(StorageFolder, "integration_report.csv");

            Console.WriteLine("\n--- ЧАСТИНА 1. Async-видача з автозбереженням: усі модулі на місці ---");
            await run("1.1 Асинхронна видача книги і збереження звіту", async () =>
            {
                var loan = await workflow.BorrowAndSaveAsync(lesya.Id, kobzar.Id, csvPath, 0, CancellationToken.None);
                Console.WriteLine($"  Видано матеріал ID {loan.ItemId} читачу ID {loan.ReaderId}.");
            });
            check("Репозиторій: доступно 3 матеріали з 4", service.GetAllAvailableItems().Count == 3);
            check("Події: ItemBorrowed дійшла до статистики й сповіщень",
                statistics.BorrowedCount == 1 && notifier.Messages.Any(m => m.Contains("видано")));
            check("Події: журнал предметної області містить ItemBorrowed",
                eventsJournal.Entries.Any(e => e.Contains("ItemBorrowed")));

            await run("1.2 Асинхронна й синхронна перевірка збереженого звіту", async () =>
            {
                var verify = await reports.VerifyAsync(csvPath, CancellationToken.None);
                Console.WriteLine("  Async: " + (verify.IsSuccess ? verify.Value : verify.Error));
                check("Звітність: асинхронна перевірка файлу пройшла", verify.IsSuccess);

                string syncMessage;
                bool syncOk = reports.Verify(csvPath, out syncMessage);
                Console.WriteLine("  Sync: " + syncMessage);
                check("Звітність: синхронна перевірка того самого файлу пройшла", syncOk);
            });

            int violationsBefore = statistics.ViolationsCount;
            await run("1.3 Повторна видача тієї самої книги: бізнес-виняток крізь await", async () =>
                await workflow.BorrowAndSaveAsync(franko.Id, kobzar.Id, csvPath, 0, CancellationToken.None));
            check("Події: RuleViolated зафіксовано статистикою", statistics.ViolationsCount == violationsBefore + 1);

            Console.WriteLine("\n--- ЧАСТИНА 2. Валідація в async-методах ---");
            await run("2.1 Книга з порожньою назвою", async () =>
                await workflow.AddBookAsync("   ", "Автор", 100, 20, CancellationToken.None));
            await run("2.2 Книга з від'ємною кількістю сторінок", async () =>
                await workflow.AddBookAsync("Тест", "Автор", -5, 20, CancellationToken.None));
            await run("2.3 Коректна книга", async () =>
            {
                var book = await workflow.AddBookAsync("Захар Беркут", "Іван Франко", 250, 20, CancellationToken.None);
                Console.WriteLine($"  Додано: {book.GetInfo()}");
            });
            check("Валідація: некоректні дані не потрапили в репозиторій, коректна книга додана",
                service.GetAllItems().Count == 5 && statistics.AddedCount == 5);

            Console.WriteLine("\n--- ЧАСТИНА 3. Скасування ---");
            string[] reportBefore = null;
            await run("3.1 Знімок збереженого звіту перед скасуванням", async () =>
            {
                reportBefore = await reports.ReadReportAsync(csvPath, CancellationToken.None);
                Console.WriteLine($"  Рядків у звіті: {reportBefore.Length}");
            });

            await run("3.2 Скасування посеред збереження звіту (60 мс на рядок, скасування через 80 мс)", async () =>
            {
                using (var cts = new CancellationTokenSource(80))
                {
                    await workflow.BorrowAndSaveAsync(franko.Id, orwell.Id, csvPath, 60, cts.Token);
                }
            });
            check("Бізнес-логіка: видача залишилась у системі (скасовано лише збереження)", !orwell.IsAvailable);

            await run("3.3 Перевірка файлу після скасування", async () =>
            {
                var reportAfter = await reports.ReadReportAsync(csvPath, CancellationToken.None);
                check("Звітність: попередній звіт не пошкоджено", reportBefore != null && reportBefore.SequenceEqual(reportAfter));
                check("Звітність: тимчасовий файл видалено", !File.Exists(csvPath + ".tmp"));
            });

            await run("3.4 Токен скасовано до початку: видача не виконується", async () =>
            {
                using (var cts = new CancellationTokenSource())
                {
                    cts.Cancel();
                    await workflow.BorrowAndSaveAsync(lesya.Id, forbes.Id, csvPath, 0, cts.Token);
                }
            });
            check("Бізнес-логіка: журнал залишився доступним", forbes.IsAvailable);

            Console.WriteLine("\n--- ЧАСТИНА 4. Помилки ---");
            await run("4.1 Збереження звіту у неіснуючу директорію: видача зберігається, помилка у журналі", async () =>
            {
                var loan = await workflow.BorrowAndSaveAsync(lesya.Id, forest.Id, Path.Combine("no_such_dir", "report.csv"), 0, CancellationToken.None);
                Console.WriteLine($"  Видачу оформлено (ID матеріалу {loan.ItemId}), хоча звіт не збережено.");
            });
            check("Бізнес-логіка: видача оформлена попри помилку файлу", !forest.IsAvailable);

            violationsBefore = statistics.ViolationsCount;
            await run("4.2 Видача неіснуючому читачу", async () =>
                await workflow.BorrowAndSaveAsync(999, forbes.Id, csvPath, 0, CancellationToken.None));
            check("Події: порушення правила зафіксовано і тут", statistics.ViolationsCount == violationsBefore + 1);

            Console.WriteLine("\n--- ЧАСТИНА 5. Конкурентність (ЛР №7) разом з async ---");
            await run("5.1 Вісім одночасних async-видач різних книг через Task.WhenAll", async () =>
            {
                var concurrentReaders = new List<Reader>();
                var concurrentBooks = new List<Book>();

                for (int n = 0; n < 8; n++)
                {
                    var r = new Reader { Name = "Читач " + (n + 1) };
                    var b = new Book("Паралельна книга " + (n + 1), "Автор", 100 + n);
                    service.AddReader(r);
                    service.AddItem(b);
                    concurrentReaders.Add(r);
                    concurrentBooks.Add(b);
                }

                var loans = await Task.WhenAll(Enumerable.Range(0, 8)
                    .Select(n => workflow.BorrowAsync(concurrentReaders[n].Id, concurrentBooks[n].Id, CancellationToken.None)));

                Console.WriteLine($"  Оформлено видач: {loans.Length}");
                var problems = ParallelOps.VerifyConsistency(service);
                foreach (var problem in problems)
                    Console.WriteLine("  Проблема: " + problem);
                check("Конкурентність: дані узгоджені після паралельних async-видач", problems.Count == 0);
            });

            Console.WriteLine("\n--- ЧАСТИНА 6. Узгодженість sync і async, аналітика ---");
            await run("6.1 Синхронний і асинхронний експорт дають однаковий файл", async () =>
            {
                string syncPath = Path.Combine(StorageFolder, "integration_sync.csv");
                string asyncPath = Path.Combine(StorageFolder, "integration_async.csv");

                int syncCount = reports.ExportToCsv(syncPath);
                int asyncCount = await reports.ExportToCsvAsync(asyncPath, 0, CancellationToken.None);
                var syncLines = reports.ReadReport(syncPath);
                var asyncLines = await reports.ReadReportAsync(asyncPath, CancellationToken.None);

                Console.WriteLine($"  Записів: sync {syncCount}, async {asyncCount}");
                check("Звітність: файли sync і async збігаються", syncCount == asyncCount && syncLines.SequenceEqual(asyncLines));

                var analyticalLines = new AnalyticalReportBuilder(new LibraryAnalytics(service)).Build();
                check("LINQ-аналітика: звіт будується після інтеграції async", analyticalLines.Count > 0);
                check("Репозиторій: FindItems знаходить 'Кобзар'", service.FindItems(i => i.Title == "Кобзар").Count == 1);
            });

            Console.WriteLine("\n--- ЧАСТИНА 7. Логування ---");
            var logLines = logger.ReadLast(1000);
            check("Логування: початок і успіх async-операцій фіксуються (INFO)",
                logLines.Any(l => l.Contains("[INFO] Початок операції")) && logLines.Any(l => l.Contains("[INFO] Операцію виконано успішно")));
            check("Логування: скасування фіксується як WARNING", logLines.Any(l => l.Contains("[WARNING] Операцію скасовано")));
            check("Логування: порушення правил — WARNING, технічні помилки — ERROR",
                logLines.Any(l => l.Contains("[WARNING]") && l.Contains("Операція:")) && logLines.Any(l => l.Contains("[ERROR]")));
            Console.WriteLine($"  Журнал: {integrationLogPath}");

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine($"Перевірок пройдено: {passed} з {passed + failed}.");
            Console.WriteLine(failed == 0
                ? "Після інтеграції async усі модулі (репозиторій, валідація, логування, події, звітність) працездатні."
                : "УВАГА: частину перевірок не пройдено, дивіться позначки [ПРОВАЛ] вище.");
            Log.Info($"Демонстраційний сценарій ЛР №9 завершено. Перевірок пройдено: {passed} з {passed + failed}.");
        }

        // Запускає крок демонстрації через централізований обробник
        static void Step(string title, Action action)
        {
            Console.WriteLine($"\n>>> {title}");
            Executor.Execute(title, action);
        }
    }
}
