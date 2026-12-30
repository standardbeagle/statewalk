declare module 'virtual:faulty-grids' {
  const grids: Array<{ name: string; what: string; StockGrid: import('react').ComponentType<import('./StockGrid.tsx').StockGridProps> }>;
  export default grids;
}
